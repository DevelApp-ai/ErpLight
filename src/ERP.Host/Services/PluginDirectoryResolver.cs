using Microsoft.Extensions.Configuration;

namespace ERP.Host.Services;

/// <summary>
/// Resolves the plugin directory the host loads plugins from
/// (TDS v2.0 §4.11, milestone M13).
///
/// Resolution order: the ERPLIGHT_PLUGIN_DIRECTORY environment variable wins,
/// then the PluginSettings:Directory configuration key, then the ./plugins
/// default relative to the content root. The returned path is ALWAYS absolute -
/// relative plugin paths crashlooped containers before (PluginJobRunner #21 /
/// #24: a relative value ended up in a new Uri(...) at runtime); pinning the
/// contract here keeps the same failure class out of ErpLight images.
/// </summary>
public static class PluginDirectoryResolver
{
    /// <summary>Environment variable that overrides the plugin directory.</summary>
    public const string EnvironmentVariable = "ERPLIGHT_PLUGIN_DIRECTORY";

    /// <summary>Configuration key that overrides the plugin directory.</summary>
    public const string ConfigurationKey = "PluginSettings:Directory";

    /// <summary>Default plugin folder, relative to the content root.</summary>
    public const string DefaultRelativePath = "plugins";

    /// <summary>
    /// Resolves the absolute plugin directory from the environment, the
    /// configuration, or the content-root default (in that precedence).
    /// </summary>
    public static string Resolve(IConfiguration configuration, string contentRootPath)
    {
        var configured =
            Environment.GetEnvironmentVariable(EnvironmentVariable)
            ?? configuration[ConfigurationKey]
            ?? DefaultRelativePath;

        var combined = Path.IsPathRooted(configured)
            ? configured
            : Path.Combine(contentRootPath, configured);

        return Path.GetFullPath(combined);
    }
}
