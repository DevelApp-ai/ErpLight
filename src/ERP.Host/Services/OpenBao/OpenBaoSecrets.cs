namespace ERP.Host.Services.OpenBao;

/// <summary>
/// Applies OpenBao-read secrets to configuration templates (TDS v2.0 §4.2,
/// milestone M3; CloudSphereAcademy OpenBaoSecrets.FillPlaceholders pattern).
///
/// Connection strings and similar values in appsettings carry {placeholder}
/// tokens, e.g. "Server=postgres;Password={db-password};...". The values read
/// from OpenBao fill them at startup; a missing key is fail-fast (a partially
/// resolved secret must never reach the database layer).
/// </summary>
public static class OpenBaoSecrets
{
    /// <summary>
    /// Replaces every {key} token in <paramref name="template"/> with
    /// values[key]. Throws <see cref="OpenBaoException"/> listing all missing
    /// keys when the template references keys absent from <paramref name="values"/>.
    /// </summary>
    public static string FillPlaceholders(string template, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(values);

        var missing = new List<string>();
        var result = System.Text.RegularExpressions.Regex.Replace(template, "\\{([^{}]+)\\}", match =>
        {
            var key = match.Groups[1].Value;
            if (values.TryGetValue(key, out var value))
            {
                return value;
            }

            missing.Add(key);
            return match.Value;
        });

        if (missing.Count > 0)
        {
            throw new OpenBaoException(
                "Missing secret value(s) for placeholder(s): " + string.Join(", ", missing.Select(k => "{" + k + "}")));
        }

        return result;
    }
}
