using System.Data;
using System.IO;
using Microsoft.Data.SqlClient;
using Microsoft.Win32;
using SQLPrime.Core.Database;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SQLPrime.Desktop;

public partial class MainWindow : Window
{
    private readonly SqlQueryExecutor _executor = new();
    private readonly SqlServerAdminService _admin = new();
    private readonly SqlAuditLog _audit;
    private SqlConnectionProfile? _profile;
    // In-memory for the lifetime of the authenticated session only. Never serialize or log this value.
    private string? _sessionPassword;
    private IReadOnlyList<DataTable> _resultSets = Array.Empty<DataTable>();
    private bool _updatingDatabases;
    private CancellationTokenSource? _queryCancellation;
    private ScrollViewer? _lineNumberScrollViewer;

    public MainWindow()
    {
        InitializeComponent();
        var logDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SQL PRIME", "logs");
        _audit = new SqlAuditLog(Path.Combine(logDirectory, "sql-prime-audit.jsonl"));
        AuthBox_SelectionChanged(this, null!);
        QueryEditor.TextChanged += (_, _) => RefreshLineNumbers();
        QueryEditor.Loaded += (_, _) => AttachLineNumberScrollSync();
        RefreshLineNumbers();
    }

    private void RefreshLineNumbers()
    {
        if (LineNumbersBox is null || QueryEditor is null) return;
        var count = Math.Max(1, QueryEditor.LineCount);
        LineNumbersBox.Text = string.Join(Environment.NewLine, Enumerable.Range(1, count));
    }

    private void AttachLineNumberScrollSync()
    {
        _lineNumberScrollViewer = FindVisualChild<ScrollViewer>(LineNumbersBox);
        QueryEditor.AddHandler(ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler((_, args) => _lineNumberScrollViewer?.ScrollToVerticalOffset(args.VerticalOffset)), true);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void AuthBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        var sqlAuth = AuthBox.SelectedIndex == 1;
        UserBox.Visibility = PasswordBox.Visibility = sqlAuth ? Visibility.Visible : Visibility.Collapsed;
        if (!sqlAuth) { UserBox.Clear(); PasswordBox.Clear(); _sessionPassword = null; }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        ConnectButton.IsEnabled = false;
        try
        {
            var sqlAuth = AuthBox.SelectedIndex == 1;
            if (string.IsNullOrWhiteSpace(ServerBox.Text))
            {
                MessageBox.Show(this, "Escribe el nombre o dirección de la instancia SQL Server.", "Falta el servidor", MessageBoxButton.OK, MessageBoxImage.Warning);
                ServerBox.Focus();
                return;
            }
            var secret = sqlAuth ? PasswordBox.Password : null;
            if (sqlAuth && (string.IsNullOrWhiteSpace(UserBox.Text) || string.IsNullOrEmpty(secret)))
            {
                MessageBox.Show(this, "Seleccionaste Autenticación SQL. Escribe el usuario SQL y su contraseña. Si no los tienes, solicita una cuenta al administrador de SQL Server; no son necesariamente los datos de Windows.", "Faltan credenciales SQL", MessageBoxButton.OK, MessageBoxImage.Warning);
                if (string.IsNullOrWhiteSpace(UserBox.Text)) UserBox.Focus(); else PasswordBox.Focus();
                return;
            }
            var candidate = new SqlConnectionProfile("Session", ServerBox.Text.Trim(), "master", !sqlAuth,
                sqlAuth ? UserBox.Text.Trim() : null, TrustCertificateBox.IsChecked == true);
            var result = await _admin.ListDatabasesAsync(candidate, secret);
            _profile = candidate;
            _sessionPassword = secret;
            if (sqlAuth) PasswordBox.Clear();
            WorkspacePanel.Visibility = Visibility.Visible;
            ConnectPromptPanel.Visibility = Visibility.Collapsed;
            _updatingDatabases = true;
            DatabaseBox.Items.Clear();
            ObjectTree.Items.Clear();
            if (result.ResultSets.Count > 0)
            {
                foreach (DataRow row in result.ResultSets[0].Rows)
                {
                    var database = Convert.ToString(row["name"]) ?? "";
                    if (database.Length == 0) continue;
                    DatabaseBox.Items.Add(database);
                    var node = new TreeViewItem { Header = $"▣  {database}  ({row["state_desc"]})", Tag = database };
                    node.Items.Add("Cargando objetos…");
                    ObjectTree.Items.Add(node);
                }
            }
            DatabaseBox.SelectedItem = "master";
            DatabaseBox.IsEnabled = true;
            _updatingDatabases = false;
            ConnectionStatus.Text = $"Conectado · {candidate.Server}";
            ConnectionStatus.Foreground = System.Windows.Media.Brushes.LightGreen;
            FooterStatus.Text = $"Conectado a {candidate.Server}; bases visibles: {DatabaseBox.Items.Count}.";
            MessagesBox.AppendText($"Conexión correcta: {candidate.Server}{Environment.NewLine}");
            await WriteAuditSafeAsync(candidate, "Connect", "Success");
        }
        catch (SqlException ex)
        {
            _profile = null;
            _sessionPassword = null;
            WorkspacePanel.Visibility = Visibility.Collapsed;
            ConnectPromptPanel.Visibility = Visibility.Visible;
            ConnectionStatus.Text = $"Error SQL {ex.Number}";
            ConnectionStatus.Foreground = System.Windows.Media.Brushes.Salmon;
            ShowSqlError(ex);
            await WriteAuditSafeAsync(new SqlConnectionProfile("Session", ServerBox.Text), "Connect", "Failed", ex.Number);
        }
        catch (Exception ex)
        {
            ConnectionStatus.Text = "Error de conexión";
            MessagesBox.AppendText($"Error: {ex.Message}{Environment.NewLine}");
            MessageBox.Show(this, ex.Message, "No se pudo conectar", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _updatingDatabases = false; ConnectButton.IsEnabled = true; }
    }

    private async void Execute_Click(object sender, RoutedEventArgs e)
    {
        if (_profile is null) { MessageBox.Show(this, "Conéctate a una instancia antes de ejecutar.", "Sin conexión", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (string.IsNullOrWhiteSpace(QueryEditor.Text)) return;
        var profile = _profile with { Database = Convert.ToString(DatabaseBox.SelectedItem) ?? "master" };
        var started = DateTimeOffset.UtcNow;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var risk = SqlRiskClassifier.Assess(QueryEditor.Text);
            if (risk.RequiresConfirmation && !ConfirmScript(risk.Reason, QueryEditor.Text, "EJECUTAR")) return;
            if (risk.MayLoseData && !ConfirmScript("SEGUNDA CONFIRMACIÓN: " + risk.Reason, QueryEditor.Text, "ACEPTO PERDIDA DE DATOS")) return;
            QueryStatus.Text = "Ejecutando…";
            FooterStatus.Text = "La consulta está en ejecución.";
            ResultsGrid.ItemsSource = null;
            ResultSelector.Items.Clear();
            MessagesBox.Clear();
            _queryCancellation = new CancellationTokenSource();
            CancelButton.IsEnabled = true;
            var result = await _executor.ExecuteAsync(profile, QueryEditor.Text, _sessionPassword, cancellationToken: _queryCancellation.Token);
            _resultSets = result.ResultSets;
            for (var i = 0; i < _resultSets.Count; i++) ResultSelector.Items.Add($"Resultado {i + 1} ({_resultSets[i].Rows.Count} filas)");
            if (ResultSelector.Items.Count > 0) ResultSelector.SelectedIndex = 0;
            timer.Stop();
            var message = $"Completado · {result.ResultSets.Sum(t => t.Rows.Count)} filas · {result.RecordsAffected} filas afectadas · {timer.Elapsed.TotalSeconds:F2}s";
            QueryStatus.Text = message;
            FooterStatus.Text = message;
            MessagesBox.Text = message + Environment.NewLine;
            await WriteAuditSafeAsync(profile, "Query", "Success", duration: timer.ElapsedMilliseconds);
        }
        catch (SqlBatchExecutionException ex)
        {
            timer.Stop();
            var message = $"SQL {ex.SqlErrorNumber}, línea {ex.ScriptLineNumber}: {ex.Message}";
            MessagesBox.Text = message;
            QueryStatus.Text = $"Error SQL {ex.SqlErrorNumber} · línea {ex.ScriptLineNumber}";
            FooterStatus.Text = "La operación falló; revisa la línea indicada. La aplicación permanece abierta.";
            await WriteAuditSafeAsync(profile, "Query", "Failed", ex.SqlErrorNumber, timer.ElapsedMilliseconds);
        }
        catch (SqlException ex)
        {
            timer.Stop();
            ShowSqlError(ex);
            await WriteAuditSafeAsync(profile, "Query", "Failed", ex.Number, timer.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            timer.Stop();
            MessagesBox.Text = "Consulta cancelada por el usuario.";
            QueryStatus.Text = "Cancelada";
            await WriteAuditSafeAsync(profile, "Query", "Cancelled", duration: timer.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            timer.Stop();
            MessagesBox.Text = $"Error: {ex.Message}";
            QueryStatus.Text = "Falló la ejecución";
            await WriteAuditSafeAsync(profile, "Query", "Failed", duration: timer.ElapsedMilliseconds);
        }
        finally
        {
            _queryCancellation?.Dispose();
            _queryCancellation = null;
            CancelButton.IsEnabled = false;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _queryCancellation?.Cancel();

    private async void ObjectTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_profile is null || e.NewValue is not TreeViewItem node || node.Tag is not string db) return;
        try
        {
            node.Items.Clear();
            var result = await _admin.ListObjectsAsync(_profile with { Database = db }, _sessionPassword);
            if (result.ResultSets.Count == 0) return;
            var rows = result.ResultSets[0].Rows.Cast<DataRow>();
            foreach (var group in rows.GroupBy(r => Convert.ToString(r["type_desc"]) ?? "Otros").OrderBy(g => g.Key))
            {
                var category = new TreeViewItem { Header = group.Key };
                foreach (var row in group.OrderBy(r => Convert.ToString(r["schema_name"])).ThenBy(r => Convert.ToString(r["name"])))
                    category.Items.Add($"{row["schema_name"]}.{row["name"]}");
                node.Items.Add(category);
            }
            if (node.Items.Count == 0) node.Items.Add("Sin objetos visibles con los permisos actuales.");
        }
        catch (SqlException ex)
        {
            node.Items.Clear();
            node.Items.Add($"Error SQL {ex.Number}: {ex.Message}");
        }
    }

    private void DatabaseBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingDatabases && DatabaseBox.SelectedItem is string db && _profile is not null)
        {
            _profile = _profile with { Database = db };
            FooterStatus.Text = $"Base seleccionada: {db}";
        }
    }

    private void ResultSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = ResultSelector.SelectedIndex;
        if (index >= 0 && index < _resultSets.Count) ResultsGrid.ItemsSource = _resultSets[index].DefaultView;
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "SQL scripts (*.sql)|*.sql|Todos los archivos (*.*)|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) QueryEditor.Text = File.ReadAllText(dialog.FileName);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "SQL scripts (*.sql)|*.sql|Todos los archivos (*.*)|*.*", DefaultExt = ".sql", AddExtension = true };
        if (dialog.ShowDialog(this) == true) File.WriteAllText(dialog.FileName, QueryEditor.Text);
    }

    private bool ConfirmScript(string warning, string script, string requiredPhrase)
    {
        var dialog = new Window
        {
            Title = "Revisión y confirmación de script",
            Owner = this,
            Width = 760,
            Height = 640,
            MinWidth = 560,
            MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResize,
            Background = System.Windows.Media.Brushes.White
        };
        var layout = new DockPanel { Margin = new Thickness(14) };
        var warningText = new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DarkRed, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(warningText, Dock.Top);
        layout.Children.Add(warningText);
        var controls = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(controls, Dock.Bottom);
        controls.Children.Add(new TextBlock { Text = $"Escribe exactamente: {requiredPhrase}", Margin = new Thickness(0, 4, 0, 4) });
        var phrase = new TextBox { Margin = new Thickness(0, 4, 0, 4) };
        controls.Children.Add(phrase);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        var approve = new Button { Content = "Confirmar", IsDefault = true, IsEnabled = false, Background = System.Windows.Media.Brushes.DarkRed, Foreground = System.Windows.Media.Brushes.White };
        phrase.TextChanged += (_, _) => approve.IsEnabled = string.Equals(phrase.Text, requiredPhrase, StringComparison.Ordinal);
        approve.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(approve);
        controls.Children.Add(buttons);
        layout.Children.Add(controls);
        layout.Children.Add(new TextBox { Text = script, IsReadOnly = true, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas") });
        dialog.Content = layout;
        return dialog.ShowDialog() == true;
    }

    private void ShowSqlError(SqlException ex)
    {
        var details = string.Join(Environment.NewLine, ex.Errors.Cast<SqlError>().Select(err => $"SQL {err.Number}, línea {err.LineNumber}: {err.Message}"));
        if (ex.ToString().Contains("certificate", StringComparison.OrdinalIgnoreCase) || ex.ToString().Contains("certificación", StringComparison.OrdinalIgnoreCase))
            details += Environment.NewLine + Environment.NewLine + "TLS: recomendado: instala en SQL Server un certificado emitido por una CA confiable y que coincida con el nombre del servidor. Solo para desarrollo local puedes marcar 'Confiar certificado'; no lo uses como solución permanente en producción.";
        MessagesBox.Text = details;
        QueryStatus.Text = $"Error SQL {ex.Number}";
        FooterStatus.Text = "La operación falló; la aplicación permanece abierta.";
    }

    private async Task WriteAuditSafeAsync(SqlConnectionProfile profile, string operation, string outcome, int? error = null, long? duration = null)
    {
        try { await _audit.WriteAsync(new SqlAuditEvent(DateTimeOffset.UtcNow, Environment.UserName, profile.Server, profile.Database, operation, outcome, error, duration)); }
        catch (Exception ex) { MessagesBox.AppendText($"No se pudo escribir auditoría: {ex.Message}{Environment.NewLine}"); }
    }
}
