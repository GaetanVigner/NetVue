using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetVue.Core.Generators;

/// <summary>
/// Writes, at compile time, the three things NetVue otherwise discovers by
/// reflection at run time — so the same plugin code runs under NativeAOT, where
/// that reflection is either unavailable or unreliable:
///
/// 1. **[PluginApi] bindings** (every project): one direct call per attributed
///    method, registered in <c>PluginApiRegistry</c>. Replaces the
///    <c>GetMethods</c>/<c>CreateDelegate</c> scan in <c>PluginApiBuilder</c>.
/// 2. **JSON collection shapes** (every project): a factory for each generic
///    collection reachable from a <c>ReadJson&lt;T&gt;()</c> call, registered in
///    <c>NetVueJson</c>. NativeAOT cannot create <c>List&lt;double&gt;</c> by
///    reflection unless something compiled it; this is that something.
/// 3. **The static plugin catalog** (only a project that sets
///    <c>&lt;NetVueStaticPlugins&gt;true&lt;/NetVueStaticPlugins&gt;</c>): every
///    <c>IAppModule</c> in the referenced assemblies, registered in
///    <c>StaticPluginCatalog</c> — the build-time replacement for scanning a
///    <c>plugins/</c> folder.
///
/// All three are emitted as module initializers, so they run before any code of
/// their assembly does: before the host instantiates a module, before a handler
/// reads a body.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class NetVueGenerator : IIncrementalGenerator
{
    private const string AppModuleName = "NetVue.Core.IAppModule";
    private const string PluginApiAttributeName = "NetVue.Core.PluginApiAttribute";
    private const string PluginApiRequestName = "NetVue.Core.PluginApiRequest";
    private const string NetVueJsonName = "NetVue.Core.NetVueJson";

    private static readonly SymbolDisplayFormat Fqn = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // 1. Classes implementing IAppModule declared in this project.
        var modules = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
                static (ctx, ct) => ctx.SemanticModel.GetDeclaredSymbol(ctx.Node, ct) as INamedTypeSymbol)
            .Where(static symbol => symbol is not null && ImplementsAppModule(symbol))
            .Select(static (symbol, _) => DescribeModule(symbol!))
            .Where(static model => model is not null)
            .Collect();

        context.RegisterSourceOutput(
            modules.Combine(context.CompilationProvider.Select(static (c, _) => c.AssemblyName ?? "Assembly")),
            static (spc, input) => EmitPluginApi(spc, input.Left!, input.Right));

        // 2. Types read through ReadJson<T>() / NetVueJson.Deserialize<T>().
        var jsonTypes = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "ReadJson" or "Deserialize" } }
                },
                static (ctx, ct) => ReadJsonTarget(ctx, ct))
            .Where(static type => type is not null)
            .Collect();

        context.RegisterSourceOutput(
            jsonTypes.Combine(context.CompilationProvider),
            static (spc, input) => EmitJsonShapes(spc, input.Left!, input.Right));

        // 3. The static plugin catalog, opt-in per project.
        var staticPluginsEnabled = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
            options.GlobalOptions.TryGetValue("build_property.NetVueStaticPlugins", out var value)
            && string.Equals(value?.Trim(), "true", System.StringComparison.OrdinalIgnoreCase));

        context.RegisterSourceOutput(
            staticPluginsEnabled.Combine(context.CompilationProvider),
            static (spc, input) =>
            {
                if (input.Left)
                {
                    EmitStaticCatalog(spc, input.Right);
                }

                EmitTauriExports(spc, input.Right, input.Left);
            });
    }

    // ------------------------------------------------------ 4. Tauri exports

    private const string TauriAppAttributeName = "NetVue.Host.Tauri.NetVueTauriAppAttribute";

    /// <summary>
    /// For an app project referencing NetVue.Host.Tauri: the five C entry
    /// points the Tauri shell calls, written INTO the app assembly so that
    /// netvue_start can register the app's plugins and read its
    /// [NetVueTauriApp] options explicitly before starting the engine (see
    /// NetVue.Host.Tauri.NativeExports for why not from a module initializer).
    /// </summary>
    private static void EmitTauriExports(SourceProductionContext spc, Compilation compilation, bool staticPlugins)
    {
        if (compilation.Options.OutputKind != OutputKind.DynamicallyLinkedLibrary
            || !compilation.ReferencedAssemblyNames.Any(a => a.Name == "NetVue.Host.Tauri"))
        {
            return;
        }

        var configure = AllTypes(compilation.Assembly.GlobalNamespace)
            .SelectMany(t => t.GetMembers().OfType<IMethodSymbol>())
            .FirstOrDefault(m => m.IsStatic && m.Parameters.Length == 0
                && m.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == TauriAppAttributeName));

        const string Exports = "global::NetVue.Host.Tauri.NativeExports";
        const string Callers = "[global::System.Runtime.InteropServices.UnmanagedCallersOnly(EntryPoint = ";
        var sb = Header();
        sb.AppendLine("internal static class NetVueGeneratedTauriExports");
        sb.AppendLine("{");
        sb.AppendLine($"    {Callers}\"netvue_start\")]");
        sb.AppendLine("    public static int Start(nint contentRoot, int contentRootLength)");
        sb.AppendLine("    {");
        if (staticPlugins)
        {
            sb.AppendLine("        global::NetVueGeneratedStaticPlugins.Register();");
        }

        if (configure is not null)
        {
            sb.AppendLine($"        global::NetVue.Host.Tauri.NetVueTauriHost.Configure({configure.ContainingType.ToDisplayString(Fqn)}.{configure.Name}());");
        }

        sb.AppendLine($"        return {Exports}.Start(contentRoot, contentRootLength);");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    {Callers}\"netvue_window_spec\")]");
        sb.AppendLine($"    public static int WindowSpec(nint json, nint jsonLength) => {Exports}.WindowSpec(json, jsonLength);");
        sb.AppendLine();
        sb.AppendLine($"    {Callers}\"netvue_handle\")]");
        sb.AppendLine($"    public static int Handle(nint request, nint response) => {Exports}.Handle(request, response);");
        sb.AppendLine();
        sb.AppendLine($"    {Callers}\"netvue_free\")]");
        sb.AppendLine($"    public static void Free(nint pointer) => {Exports}.Free(pointer);");
        sb.AppendLine();
        sb.AppendLine($"    {Callers}\"netvue_stop\")]");
        sb.AppendLine($"    public static int Stop() => {Exports}.Stop();");
        sb.AppendLine("}");
        spc.AddSource("NetVue.TauriExports.g.cs", sb.ToString());
    }

    // ------------------------------------------------------------ 1. bindings

    private sealed class ModuleModel
    {
        public string TypeName = "";
        public string DisplayName = "";
        public List<BindingModel> Bindings = new();
    }

    private sealed class BindingModel
    {
        public string Verb = "GET";
        public string SubPath = "";
        public string? Call;
        public string? Error;
    }

    private static bool ImplementsAppModule(INamedTypeSymbol type) =>
        type.AllInterfaces.Any(i => i.ToDisplayString() == AppModuleName);

    private static ModuleModel? DescribeModule(INamedTypeSymbol type)
    {
        // Only what generated top-level code can name and construct a call on:
        // a closed, non-abstract class reachable from outside its declaring type.
        if (type.IsAbstract || type.IsGenericType || !IsNameableFromAssembly(type))
        {
            return null;
        }

        var model = new ModuleModel { TypeName = type.ToDisplayString(Fqn), DisplayName = type.Name };

        // Mirrors the reflection scan: public instance methods, inherited ones
        // included, in declaration order from the most derived type up.
        var seen = new HashSet<string>();
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var method in current.GetMembers().OfType<IMethodSymbol>())
            {
                if (method.MethodKind != MethodKind.Ordinary || method.IsStatic
                    || method.DeclaredAccessibility != Accessibility.Public
                    || !seen.Add(method.Name + "/" + method.Parameters.Length))
                {
                    continue;
                }

                var attribute = method.GetAttributes()
                    .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == PluginApiAttributeName);
                if (attribute is null)
                {
                    continue;
                }

                model.Bindings.Add(DescribeBinding(type, method, attribute));
            }
        }

        return model;
    }

    private static BindingModel DescribeBinding(INamedTypeSymbol module, IMethodSymbol method, AttributeData attribute)
    {
        var binding = new BindingModel
        {
            SubPath = attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string ?? "" : "",
        };

        foreach (var named in attribute.NamedArguments)
        {
            if (named.Key == "Method" && named.Value.Value is string verb)
            {
                binding.Verb = verb;
            }
        }

        var parameter = method.Parameters.Length == 1 ? method.Parameters[0].Type : null;
        var takesRequest = parameter?.ToDisplayString() == PluginApiRequestName;
        var takesQuery = parameter is INamedTypeSymbol { IsGenericType: true } dictionary
            && dictionary.ConstructedFrom.ToDisplayString() == "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>"
            && dictionary.TypeArguments.All(t => t.SpecialType == SpecialType.System_String);

        if (!takesRequest && !takesQuery)
        {
            // Word for word what PluginApiBuilder's reflection path says.
            binding.Error = $"'{module.Name}.{method.Name}' has [PluginApi] but its signature doesn't match " +
                "object? MethodName(IReadOnlyDictionary<string, string> query) or " +
                "object? MethodName(PluginApiRequest request) (Task<object?> returns work too).";
            return binding;
        }

        var argument = takesRequest ? "r" : "r.Query";
        var call = $"(({module.ToDisplayString(Fqn)})t).{method.Name}({argument})";
        var returnType = method.ReturnType;
        var returnName = returnType.OriginalDefinition.ToDisplayString();

        if (method.ReturnsVoid)
        {
            binding.Call = $"static (t, r) => {{ {call}; return global::System.Threading.Tasks.Task.FromResult<object?>(null); }}";
        }
        else if (returnName is "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask")
        {
            binding.Call = $"static async (t, r) => {{ await {call}; return null; }}";
        }
        else if (returnName is "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>")
        {
            binding.Call = $"static async (t, r) => (object?)await {call}";
        }
        else
        {
            binding.Call = $"static (t, r) => global::System.Threading.Tasks.Task.FromResult<object?>({call})";
        }

        return binding;
    }

    private static void EmitPluginApi(SourceProductionContext spc, ImmutableArray<ModuleModel?> modules, string assemblyName)
    {
        var distinct = modules.Where(m => m is not null).GroupBy(m => m!.TypeName).Select(g => g.First()!).ToList();
        if (distinct.Count == 0)
        {
            return;
        }

        var sb = Header();
        sb.AppendLine("file static class NetVueGeneratedPluginApi");
        sb.AppendLine("{");
        sb.AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine("    internal static void Register()");
        sb.AppendLine("    {");
        foreach (var module in distinct)
        {
            sb.AppendLine($"        global::NetVue.Core.PluginApiRegistry.Register(typeof({module.TypeName}), new global::NetVue.Core.PluginApiBinding[]");
            sb.AppendLine("        {");
            foreach (var binding in module.Bindings)
            {
                sb.Append($"            new({Literal(binding.Verb)}, {Literal(binding.SubPath)}, ");
                sb.AppendLine(binding.Error is null ? $"{binding.Call})," : $"null, {Literal(binding.Error)}),");
            }

            sb.AppendLine("        });");
        }

        sb.AppendLine("    }");
        sb.AppendLine("}");
        spc.AddSource($"NetVue.PluginApi.{Sanitize(assemblyName)}.g.cs", sb.ToString());
    }

    // ------------------------------------------------------- 2. JSON shapes

    private static ITypeSymbol? ReadJsonTarget(GeneratorSyntaxContext ctx, System.Threading.CancellationToken ct)
    {
        if (ctx.SemanticModel.GetSymbolInfo(ctx.Node, ct).Symbol is not IMethodSymbol { IsGenericMethod: true } method)
        {
            return null;
        }

        var owner = method.ContainingType?.ToDisplayString();
        var isReadJson = method.Name == "ReadJson" && owner == PluginApiRequestName;
        var isDeserialize = method.Name == "Deserialize" && owner == NetVueJsonName;
        return isReadJson || isDeserialize ? method.TypeArguments[0] : null;
    }

    private static void EmitJsonShapes(SourceProductionContext spc, ImmutableArray<ITypeSymbol?> roots, Compilation compilation)
    {
        var lines = new SortedSet<string>(System.StringComparer.Ordinal);
        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var root in roots)
        {
            if (root is not null)
            {
                Walk(root, compilation, visited, lines);
            }
        }

        if (lines.Count == 0)
        {
            return;
        }

        var sb = Header();
        sb.AppendLine("file static class NetVueGeneratedJsonShapes");
        sb.AppendLine("{");
        sb.AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine("    internal static void Register()");
        sb.AppendLine("    {");
        foreach (var line in lines)
        {
            sb.Append("        ").AppendLine(line);
        }

        sb.AppendLine("    }");
        sb.AppendLine("}");
        spc.AddSource($"NetVue.JsonShapes.{Sanitize(compilation.AssemblyName ?? "Assembly")}.g.cs", sb.ToString());
    }

    private static void Walk(ITypeSymbol type, Compilation compilation, HashSet<ITypeSymbol> visited, SortedSet<string> lines)
    {
        if (!visited.Add(type) || type is ITypeParameterSymbol || type.IsAnonymousType)
        {
            return;
        }

        if (type is IArrayTypeSymbol array)
        {
            Walk(array.ElementType, compilation, visited, lines);
            if (array.Rank == 1 && array.ElementType.SpecialType != SpecialType.System_Byte
                && IsNameable(array.ElementType, compilation))
            {
                lines.Add($"global::NetVue.Core.NetVueJson.RegisterArray<{Name(array.ElementType)}>();");
            }

            return;
        }

        if (type is not INamedTypeSymbol named)
        {
            return;
        }

        if (named.IsGenericType)
        {
            var definition = named.ConstructedFrom.ToDisplayString();
            if (definition == "System.Nullable<T>")
            {
                Walk(named.TypeArguments[0], compilation, visited, lines);
                return;
            }

            if (TryCollection(named, definition, compilation, visited, lines))
            {
                return;
            }
        }

        // Plain data types only: the framework's own types are either scalars
        // NetVueJson reads natively or not something a body deserializes into.
        var ns = named.ContainingNamespace?.ToDisplayString() ?? "";
        if (ns == "System" || ns.StartsWith("System.", System.StringComparison.Ordinal) || named.TypeKind == TypeKind.Enum)
        {
            return;
        }

        foreach (var member in named.GetMembers())
        {
            switch (member)
            {
                case IPropertySymbol { IsStatic: false, DeclaredAccessibility: Accessibility.Public, IsIndexer: false } property:
                    Walk(property.Type, compilation, visited, lines);
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Public } constructor:
                    foreach (var parameter in constructor.Parameters)
                    {
                        Walk(parameter.Type, compilation, visited, lines);
                    }

                    break;
            }
        }
    }

    private static bool TryCollection(
        INamedTypeSymbol named, string definition, Compilation compilation,
        HashSet<ITypeSymbol> visited, SortedSet<string> lines)
    {
        string? concrete = null;
        var isDictionary = false;
        var arguments = named.TypeArguments;

        switch (definition)
        {
            case "System.Collections.Generic.List<T>":
            case "System.Collections.Generic.IList<T>":
            case "System.Collections.Generic.ICollection<T>":
            case "System.Collections.Generic.IEnumerable<T>":
            case "System.Collections.Generic.IReadOnlyList<T>":
            case "System.Collections.Generic.IReadOnlyCollection<T>":
                concrete = "global::System.Collections.Generic.List<{0}>";
                break;
            case "System.Collections.Generic.HashSet<T>":
            case "System.Collections.Generic.ISet<T>":
            case "System.Collections.Generic.IReadOnlySet<T>":
                concrete = "global::System.Collections.Generic.HashSet<{0}>";
                break;
            case "System.Collections.Generic.Dictionary<TKey, TValue>":
            case "System.Collections.Generic.IDictionary<TKey, TValue>":
            case "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>":
                if (arguments[0].SpecialType != SpecialType.System_String)
                {
                    return true;
                }

                concrete = "global::System.Collections.Generic.Dictionary<string, {0}>";
                isDictionary = true;
                break;
            default:
                return false;
        }

        var element = isDictionary ? arguments[1] : arguments[0];
        Walk(element, compilation, visited, lines);
        if (!IsNameable(named, compilation))
        {
            return true;
        }

        var elementName = Name(element);
        var concreteName = string.Format(concrete, elementName);
        lines.Add(isDictionary
            ? $"global::NetVue.Core.NetVueJson.RegisterDictionary<{Name(named)}, {concreteName}, {elementName}>(static () => new {concreteName}());"
            : $"global::NetVue.Core.NetVueJson.RegisterCollection<{Name(named)}, {concreteName}, {elementName}>(static () => new {concreteName}());");
        return true;
    }

    // --------------------------------------------------- 3. static catalogue

    private static readonly HashSet<string> FrameworkAssemblies = new()
    {
        "NetVue.Core", "NetVue.Engine", "NetVue.Host", "NetVue.Host.Tauri",
    };

    private static void EmitStaticCatalog(SourceProductionContext spc, Compilation compilation)
    {
        var registrations = new List<(string Folder, string Type)>();
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            // Only assemblies built against NetVue.Core can contain a module,
            // which keeps this from walking every type of the framework.
            if (FrameworkAssemblies.Contains(assembly.Name)
                || !assembly.Modules.Any(m => m.ReferencedAssemblies.Any(r => r.Name == "NetVue.Core")))
            {
                continue;
            }

            var module = AllTypes(assembly.GlobalNamespace).FirstOrDefault(t =>
                t.TypeKind == TypeKind.Class && !t.IsAbstract && !t.IsGenericType
                && t.DeclaredAccessibility == Accessibility.Public
                && ImplementsAppModule(t)
                && t.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public));

            if (module is not null)
            {
                registrations.Add((assembly.Name, module.ToDisplayString(Fqn)));
            }
        }

        var sb = Header();
        // Named (not file-scoped) and callable: the generated Tauri exports call
        // Register() explicitly, because a module initializer only runs once
        // something calls into its assembly, and in a NativeAOT library nothing
        // might. Idempotent — StaticPluginCatalog ignores a repeated folder.
        sb.AppendLine("internal static class NetVueGeneratedStaticPlugins");
        sb.AppendLine("{");
        sb.AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine("    internal static void Register()");
        sb.AppendLine("    {");
        foreach (var (folder, type) in registrations.OrderBy(r => r.Folder, System.StringComparer.Ordinal))
        {
            sb.AppendLine($"        global::NetVue.Core.StaticPluginCatalog.Register({Literal(folder)}, static () => new {type}());");
        }

        sb.AppendLine("    }");
        sb.AppendLine("}");
        spc.AddSource("NetVue.StaticPlugins.g.cs", sb.ToString());
    }

    private static IEnumerable<INamedTypeSymbol> AllTypes(INamespaceSymbol ns)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            yield return type;
        }

        foreach (var child in ns.GetNamespaceMembers())
        {
            foreach (var type in AllTypes(child))
            {
                yield return type;
            }
        }
    }

    // --------------------------------------------------------------- helpers

    private static bool IsNameableFromAssembly(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected
                or Accessibility.ProtectedAndInternal)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNameable(ITypeSymbol type, Compilation compilation)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                return IsNameable(array.ElementType, compilation);
            case INamedTypeSymbol named:
                if (named.IsAnonymousType || !compilation.IsSymbolAccessibleWithin(named, compilation.Assembly))
                {
                    return false;
                }

                return named.TypeArguments.All(t => IsNameable(t, compilation));
            default:
                return false;
        }
    }

    private static string Name(ITypeSymbol type) =>
        type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    private static StringBuilder Header()
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/> by NetVue.Core.Generators");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        return sb;
    }

    private static string Literal(string value) =>
        SymbolDisplay.FormatLiteral(value, quote: true);

    private static string Sanitize(string name)
    {
        var chars = name.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
        return new string(chars);
    }
}
