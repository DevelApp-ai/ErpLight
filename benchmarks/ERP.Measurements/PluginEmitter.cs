using DevelApp.Utility.Model;
using ERP.SharedKernel.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ERP.Measurements;

/// <summary>
/// Emits synthetic plugin assemblies with Roslyn so the measurement suites can
/// scale the plugin count (1/5/10/20+), inject deliberate failures, and build
/// per-plugin dependency copies without depending on the real plugin packages
/// (ErpLight issue #6).
/// </summary>
internal static class PluginEmitter
{
    public static string ModuleFor(int index) => "ErpLightBench" + index.ToString("D2");

    public static string NameFor(int index) => "BenchPlugin" + index;

    public static string EmitPlugin(string subfolder, int index)
    {
        Directory.CreateDirectory(subfolder);
        var name = NameFor(index);
        return Emit(Path.Combine(subfolder, name + ".dll"), name, PluginSource(index, ctorThrows: false, initThrows: false), Array.Empty<string>());
    }

    public static string EmitCtorThrowingPlugin(string subfolder)
    {
        Directory.CreateDirectory(subfolder);
        var name = NameFor(901);
        return Emit(Path.Combine(subfolder, name + ".dll"), name, PluginSource(901, ctorThrows: true, initThrows: false), Array.Empty<string>());
    }

    public static string EmitInitThrowingPlugin(string subfolder)
    {
        Directory.CreateDirectory(subfolder);
        var name = NameFor(902);
        return Emit(Path.Combine(subfolder, name + ".dll"), name, PluginSource(902, ctorThrows: false, initThrows: true), Array.Empty<string>());
    }

    public static string EmitDemoLib(string directory, string version)
    {
        Directory.CreateDirectory(directory);
        var source =
            "using System.Reflection;\n" +
            "[assembly: AssemblyVersion(\"" + version + ".0\")]\n" +
            "namespace Bench.DemoLib\n" +
            "{\n" +
            "    public static class Info\n" +
            "    {\n" +
            "        public static string Version => \"" + version + "\";\n" +
            "    }\n" +
            "}\n";
        return Emit(Path.Combine(directory, "Bench.DemoLib.dll"), "Bench.DemoLib", source, Array.Empty<string>());
    }

    public static string EmitConflictPlugin(string subfolder, string suffix, string demoLibPath)
    {
        Directory.CreateDirectory(subfolder);
        var name = "ConflictPlugin" + suffix;
        var module = "ErpLightBenchC" + suffix;
        var source = ConflictPluginSource(name, module, suffix);
        return Emit(Path.Combine(subfolder, name + ".dll"), name, source, new[] { demoLibPath });
    }

    private static string PluginSource(int index, bool ctorThrows, bool initThrows)
    {
        var name = NameFor(index);
        var ctor = ctorThrows
            ? "        public " + name + "Module() => throw new System.InvalidOperationException(\"" + name + ": deliberate constructor failure\");\n"
            : string.Empty;
        var init = initThrows
            ? "        public System.Threading.Tasks.Task InitializeAsync(System.IServiceProvider serviceProvider)\n" +
              "        {\n" +
              "            throw new System.InvalidOperationException(\"" + name + ": deliberate InitializeAsync failure\");\n" +
              "        }\n"
            : "        public System.Threading.Tasks.Task InitializeAsync(System.IServiceProvider serviceProvider) => System.Threading.Tasks.Task.CompletedTask;\n";
        return
            "using System;\n" +
            "using System.Threading.Tasks;\n" +
            "using DevelApp.Utility.Model;\n" +
            "using ERP.SharedKernel.Contracts;\n" +
            "using Microsoft.AspNetCore.Builder;\n" +
            "using Microsoft.Extensions.DependencyInjection;\n" +
            "using Microsoft.Extensions.Diagnostics.HealthChecks;\n" +
            "namespace BenchPluginNs" + index + "\n" +
            "{\n" +
            "    public sealed class " + name + "Module : IPluginModule\n" +
            "    {\n" +
            ctor +
            "        public IdentifierString Name => \"" + name + "\";\n" +
            "        public NamespaceString Module => \"" + ModuleFor(index) + "\";\n" +
            "        public string? Description => \"Synthetic measurement plugin " + index + "\";\n" +
            "        public SemanticVersionNumber Version => new SemanticVersionNumber(1, 0, 0);\n" +
            "        public string ModuleId => \"bench.plugin" + index + "\";\n" +
            "        public string DisplayName => \"Bench Plugin " + index + "\";\n" +
            "        public void ConfigureServices(IServiceCollection services) { }\n" +
            "        public void Configure(IApplicationBuilder app) { }\n" +
            init +
            "        public Task ShutdownAsync() => Task.CompletedTask;\n" +
            "        public Task<HealthStatus> CheckHealthAsync() => Task.FromResult(HealthStatus.Healthy);\n" +
            "    }\n" +
            "}\n";
    }

    private static string ConflictPluginSource(string name, string module, string suffix)
    {
        return
            "using System;\n" +
            "using System.Threading.Tasks;\n" +
            "using DevelApp.Utility.Model;\n" +
            "using ERP.SharedKernel.Contracts;\n" +
            "using Microsoft.AspNetCore.Builder;\n" +
            "using Microsoft.Extensions.DependencyInjection;\n" +
            "using Microsoft.Extensions.Diagnostics.HealthChecks;\n" +
            "namespace BenchConflict" + suffix + "\n" +
            "{\n" +
            "    public sealed class " + name + "Module : IPluginModule\n" +
            "    {\n" +
            "        public string? ObservedDemoLibVersion { get; private set; }\n" +
            "        public IdentifierString Name => \"" + name + "\";\n" +
            "        public NamespaceString Module => \"" + module + "\";\n" +
            "        public string? Description => \"Dependency conflict measurement plugin " + suffix + "\";\n" +
            "        public SemanticVersionNumber Version => new SemanticVersionNumber(1, 0, 0);\n" +
            "        public string ModuleId => \"bench.conflict." + suffix.ToLowerInvariant() + "\";\n" +
            "        public string DisplayName => \"Conflict Plugin " + suffix + "\";\n" +
            "        public void ConfigureServices(IServiceCollection services) { }\n" +
            "        public void Configure(IApplicationBuilder app) { }\n" +
            "        public Task InitializeAsync(IServiceProvider serviceProvider)\n" +
            "        {\n" +
            "            ObservedDemoLibVersion = Bench.DemoLib.Info.Version;\n" +
            "            return Task.CompletedTask;\n" +
            "        }\n" +
            "        public Task ShutdownAsync() => Task.CompletedTask;\n" +
            "        public Task<HealthStatus> CheckHealthAsync() => Task.FromResult(HealthStatus.Healthy);\n" +
            "    }\n" +
            "}\n";
    }

    private static string Emit(string dllPath, string assemblyName, string source, IReadOnlyList<string> extraReferencePaths)
    {
        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Task).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(IServiceProvider).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(IPluginModule).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(NamespaceString).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(IApplicationBuilder).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(IServiceCollection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(HealthStatus).Assembly.Location)
        };
        foreach (var path in extraReferencePaths)
        {
            references.Add(MetadataReference.CreateFromFile(path));
        }
        // Close CS0012 gaps: IPluginModule inherits RPCF's IPluginClass (lives in
        // DevelApp.RuntimePluggableClassFactory.Interface) and the compiler needs the
        // System.Runtime identity for base types like Enum. Adding every assembly the
        // SharedKernel references covers both transitively.
        foreach (var name in typeof(IPluginModule).Assembly.GetReferencedAssemblies())
        {
            try
            {
                var referenced = System.Reflection.Assembly.Load(name.FullName);
                references.Add(MetadataReference.CreateFromFile(referenced.Location));
            }
            catch
            {
                // referenced assemblies that cannot be loaded are skipped; the
                // explicit references above already cover the direct needs
            }
        }

        var compilation = CSharpCompilation.Create(
            assemblyName,
            new[] { CSharpSyntaxTree.ParseText(source) },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithOptimizationLevel(OptimizationLevel.Release));

        Directory.CreateDirectory(Path.GetDirectoryName(dllPath)!);
        using var stream = File.Create(dllPath);
        var result = compilation.Emit(stream);
        if (!result.Success)
        {
            var errors = string.Join("; ", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            throw new InvalidOperationException("Synthetic plugin emission failed for " + assemblyName + ": " + errors);
        }
        return dllPath;
    }
}
