using ERP.SharedKernel.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace ERP.Host.Services;

/// <summary>
/// Registers the per-plugin authorization policies (TDS v2.0 §4.1,
/// milestone M9) when the authorization options are first resolved,
/// reading the loaded plugins from the plugin-manager singleton. Deferred
/// to options time so the final plugin-manager registration (including
/// WebApplicationFactory replacements in tests) applies.
/// </summary>
public sealed class PluginAuthorizationSetup : IConfigureOptions<AuthorizationOptions>
{
    private readonly PluginManager _pluginManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginAuthorizationSetup"/>
    /// class.
    /// </summary>
    /// <param name="pluginManager">The plugin manager holding the loaded plugins.</param>
    public PluginAuthorizationSetup(PluginManager pluginManager)
    {
        _pluginManager = pluginManager ?? throw new ArgumentNullException(nameof(pluginManager));
    }

    /// <inheritdoc />
    public void Configure(AuthorizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        PluginApiMapper.AddPluginPolicies(options, _pluginManager.LoadedPlugins);
    }
}
