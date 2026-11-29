using System.Text.RegularExpressions;

namespace SQLPrime.Core.Database;

public sealed record SqlRiskAssessment(bool RequiresConfirmation, bool MayLoseData, string Reason);

/// <summary>Conservative keyword heuristic for a UI warning, not a SQL parser or security boundary.</summary>
public static partial class SqlRiskClassifier
{
    [GeneratedRegex(@"\b(DELETE|UPDATE|INSERT|MERGE|DROP|TRUNCATE|ALTER|CREATE|EXEC(?:UTE)?|RESTORE|BACKUP|DBCC|KILL|GRANT|REVOKE|DENY)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RiskyCommand();
    [GeneratedRegex(@"REPAIR_ALLOW_DATA_LOSS", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DataLossRepair();

    public static SqlRiskAssessment Assess(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return new(false, false, "");
        var loss = DataLossRepair().IsMatch(sql);
        var risky = loss || RiskyCommand().IsMatch(sql);
        return new(risky, loss, loss
            ? "REPAIR_ALLOW_DATA_LOSS puede eliminar datos irrecuperables. Restaura un respaldo probado primero."
            : risky ? "El script contiene comandos que pueden modificar datos, permisos o estado de la instancia." : "Consulta sin palabras clave de modificación detectadas.");
    }
}
