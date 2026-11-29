using System.Data;
using System.IO;
using Microsoft.Data.SqlClient;
using Microsoft.Win32;
using SQLPrime.Core.Database;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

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
    private ScrollViewer? _queryEditorScrollViewer;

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
        var count = Math.Max(1, QueryEditor.Text.Count(ch => ch == '\n') + 1);
        LineNumbersBox.Text = string.Join(Environment.NewLine, Enumerable.Range(1, count));
        _lineNumberScrollViewer?.ScrollToVerticalOffset(_queryEditorScrollViewer?.VerticalOffset ?? 0);
    }

    private void AttachLineNumberScrollSync()
    {
        _lineNumberScrollViewer = FindVisualChild<ScrollViewer>(LineNumbersBox);
        _queryEditorScrollViewer = FindVisualChild<ScrollViewer>(QueryEditor);
        if (_queryEditorScrollViewer is not null)
        {
            _queryEditorScrollViewer.ScrollChanged -= QueryEditorScrollViewer_ScrollChanged;
            _queryEditorScrollViewer.ScrollChanged += QueryEditorScrollViewer_ScrollChanged;
        }
    }

    private void QueryEditorScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) =>
        _lineNumberScrollViewer?.ScrollToVerticalOffset(e.VerticalOffset);

    private void SelectScriptLine(int oneBasedLine)
    {
        var totalLines = Math.Max(1, QueryEditor.Text.Count(ch => ch == '\n') + 1);
        var zeroBased = Math.Clamp(oneBasedLine - 1, 0, totalLines - 1);
        var start = QueryEditor.GetCharacterIndexFromLineIndex(zeroBased);
        var length = QueryEditor.GetLineLength(zeroBased);
        QueryEditor.Focus();
        QueryEditor.Select(start, Math.Max(0, length));
        QueryEditor.ScrollToLine(zeroBased);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is not Visual && parent is not Visual3D) return null;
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
            if (risk.RequiresConfirmation && !ConfirmScript(risk.Reason, QueryEditor.Text)) return;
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
            FooterStatus.Text = "La operación falló; se seleccionó la línea indicada. La aplicación permanece abierta.";
            SelectScriptLine(ex.ScriptLineNumber);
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

    private void Maintenance_Click(object sender, RoutedEventArgs e)
    {
        if (_profile is null) return;
        var choice = PromptSelection("Mantenimiento", "Elige una operación. Se cargará como script revisable; no se ejecuta automáticamente.",
            "DBCC CHECKDB (solo diagnóstico)", "Actualizar estadísticas", "Reconstruir todos los índices");
        if (choice is null) return;
        var database = Convert.ToString(DatabaseBox.SelectedItem) ?? "master";
        QueryEditor.Text = choice switch
        {
            "DBCC CHECKDB (solo diagnóstico)" => SqlAdminScriptBuilder.CheckDatabase(database),
            "Actualizar estadísticas" => SqlAdminScriptBuilder.UpdateStatistics(database),
            "Reconstruir todos los índices" => SqlAdminScriptBuilder.RebuildAllIndexes(database),
            _ => string.Empty
        };
        MessagesBox.Text = choice == "Reconstruir todos los índices"
            ? "Vista previa cargada. Rebuild puede bloquear tablas, consumir CPU/I/O y crecer el log. Revisa el script y confirma ambas listas antes de ejecutar."
            : "Vista previa cargada. Revisa el script y los permisos antes de ejecutar.";
    }

    private async void BackupRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_profile is null) return;
        var choice = PromptSelection("Backup / Restore", "Las rutas son del SERVIDOR SQL (no necesariamente de este equipo). Elige una acción:",
            "Backup completo", "Backup diferencial", "Backup del log", "Verificar backup", "Restaurar backup FULL a una base nueva");
        if (choice is null) return;
        try
        {
            if (choice.StartsWith("Backup ", StringComparison.Ordinal))
            {
                var kind = choice switch
                {
                    "Backup completo" => SqlBackupKind.Full,
                    "Backup diferencial" => SqlBackupKind.Differential,
                    _ => SqlBackupKind.TransactionLog
                };
                var db = Convert.ToString(DatabaseBox.SelectedItem) ?? "master";
                var defaultFile = $"C:\\SQLBackups\\{db}_{DateTime.Now:yyyyMMdd_HHmmss}.bak";
                var path = PromptText("Ruta de backup en el servidor", "Escribe una ruta absoluta existente y accesible para el servicio SQL Server (UNC para servidor remoto):", defaultFile);
                if (string.IsNullOrWhiteSpace(path)) return;
                QueryEditor.Text = SqlAdminScriptBuilder.Backup(db, path, kind);
                MessagesBox.Text = kind == SqlBackupKind.TransactionLog
                    ? "Vista previa cargada. BACKUP LOG requiere recovery model FULL o BULK_LOGGED y una cadena de backups válida."
                    : "Vista previa cargada. La ruta se interpreta en el servidor SQL; la carpeta debe existir y el servicio debe poder escribirla.";
            }
            else if (choice == "Verificar backup")
            {
                var path = PromptText("Verificar backup", "Ruta del archivo vista desde el servidor SQL:", "C:\\SQLBackups\\database.bak");
                if (string.IsNullOrWhiteSpace(path)) return;
                QueryEditor.Text = SqlAdminScriptBuilder.VerifyBackup(path);
                MessagesBox.Text = "Vista previa cargada. RESTORE VERIFYONLY verifica legibilidad, no garantiza que la base se pueda restaurar.";
            }
            else
            {
                var backupPath = PromptText("Restaurar backup FULL", "Ruta absoluta del backup accesible al servicio SQL Server:", "C:\\SQLBackups\\database_full.bak");
                if (string.IsNullOrWhiteSpace(backupPath)) return;
                var target = PromptText("Base destino nueva", "Nombre de una base que todavía no exista (no se sobrescriben bases existentes):", "SQLPrime_Restored");
                if (string.IsNullOrWhiteSpace(target)) return;
                var directory = PromptText("Carpeta destino en el servidor", "Carpeta de datos existente y accesible al servicio SQL Server:", "C:\\SQLData");
                if (string.IsNullOrWhiteSpace(directory)) return;

                FooterStatus.Text = "Leyendo FILELISTONLY del backup…";
                var metadata = await _executor.ExecuteAsync(_profile with { Database = "master" }, SqlAdminScriptBuilder.FileListOnly(backupPath), _sessionPassword);
                if (metadata.ResultSets.Count == 0) throw new InvalidOperationException("SQL Server no devolvió FILELISTONLY para ese archivo.");
                var files = metadata.ResultSets[0].Rows.Cast<DataRow>()
                    .Select(row => (Convert.ToString(row["LogicalName"]) ?? "", Convert.ToString(row["Type"]) ?? "D"))
                    .ToList();
                QueryEditor.Text = SqlAdminScriptBuilder.RestoreFullBackup(target, backupPath, directory, files);
                MessagesBox.Text = "Vista previa de RESTORE cargada. Se verifica el backup y se restaura como base nueva con MOVE; no sobrescribe una base existente. Revisa rutas, espacio, permisos y ambas listas de confirmación antes de ejecutar.";
            }
        }
        catch (SqlException ex) { ShowSqlError(ex); }
        catch (Exception ex)
        {
            MessagesBox.Text = $"No se pudo preparar el script: {ex.Message}";
            FooterStatus.Text = "No se ejecutó ninguna operación.";
        }
    }

    private string? PromptSelection(string title, string prompt, params string[] options)
    {
        var dialog = new Window { Title = title, Owner = this, Width = 520, Height = 220, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, Background = System.Windows.Media.Brushes.White };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var selector = new ComboBox { Margin = new Thickness(0, 4, 0, 12), SelectedIndex = 0 };
        selector.Items.Add("— Selecciona —");
        foreach (var option in options) selector.Items.Add(option);
        panel.Children.Add(selector);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Cancelar", IsCancel = true });
        var ok = new Button { Content = "Continuar", IsDefault = true, IsEnabled = false };
        selector.SelectionChanged += (_, _) => ok.IsEnabled = selector.SelectedIndex > 0;
        ok.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        return dialog.ShowDialog() == true ? selector.SelectedItem as string : null;
    }

    private string? PromptText(string title, string prompt, string initialValue)
    {
        var dialog = new Window { Title = title, Owner = this, Width = 600, Height = 230, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, Background = System.Windows.Media.Brushes.White };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var value = new TextBox { Text = initialValue, Margin = new Thickness(0, 4, 0, 12) };
        panel.Children.Add(value);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Cancelar", IsCancel = true });
        var ok = new Button { Content = "Aceptar", IsDefault = true };
        ok.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        return dialog.ShowDialog() == true ? value.Text : null;
    }

    private bool ConfirmScript(string warning, string script)
    {
        var dialog = new Window
        {
            Title = "Revisión y confirmación de script",
            Owner = this,
            Width = 780,
            Height = 680,
            MinWidth = 580,
            MinHeight = 460,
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
        controls.Children.Add(new TextBlock { Text = "Selecciona ambas confirmaciones para continuar:", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 4) });
        var executeChoice = new ComboBox { Margin = new Thickness(0, 4, 0, 4), MinWidth = 250 };
        executeChoice.Items.Add("— Selecciona una acción —");
        executeChoice.Items.Add("EJECUTAR");
        executeChoice.SelectedIndex = 0;
        var lossChoice = new ComboBox { Margin = new Thickness(0, 4, 0, 4), MinWidth = 250 };
        lossChoice.Items.Add("— Selecciona la aceptación de riesgo —");
        lossChoice.Items.Add("ACEPTO PERDIDA DE DATOS");
        lossChoice.SelectedIndex = 0;
        controls.Children.Add(executeChoice);
        controls.Children.Add(lossChoice);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        var approve = new Button { Content = "Continuar", IsDefault = true, IsEnabled = false, Background = System.Windows.Media.Brushes.DarkRed, Foreground = System.Windows.Media.Brushes.White };
        void UpdateApproval() => approve.IsEnabled = executeChoice.SelectedIndex == 1 && lossChoice.SelectedIndex == 1;
        executeChoice.SelectionChanged += (_, _) => UpdateApproval();
        lossChoice.SelectionChanged += (_, _) => UpdateApproval();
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
