using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using MediaEngine.Plugins;

namespace MediaEngine.Application.Tests;

/// <summary>
/// Health pass WP27 (D8): the plugin kit (<c>MediaEngine.Plugins</c>, the assembly plugin programs reference) is written down
/// member by member, so the move of the plugin host services can be shown to leave it untouched. The Api tests already
/// pin the kit's public type names; this one pins every public and protected member, with its signature, base type,
/// interfaces and constant values, and a hash of that text. The approved text was taken from the unmoved code.
/// </summary>
public sealed class PluginKitSurfaceFingerprintTests
{
    private const string ApprovedFile = "plugin-kit-surface.approved.txt";

    [Fact]
    public void ThePluginKitsPublicSurface_IsExactlyTheApprovedText()
    {
        var assembly = typeof(ITuvimaPlugin).Assembly;
        var lines = new List<string>();
        foreach (var type in assembly.GetExportedTypes().OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            Describe(type, lines);
        }

        var body = string.Join('\n', lines);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
        var actual = string.Join('\n',
        [
            "# The plugin kit's public surface: every public type of the assembly plugin programs reference, with its public and protected members.",
            "# Moving the plugin host services must leave this file unchanged (health pass WP27). Accept an intended change by copying the .received file over this one.",
            $"assembly {assembly.GetName().Name}",
            $"# {lines.Count} lines, sha256 {hash}",
            body,
        ]) + "\n";

        var approvedPath = Path.Combine(FindTestsFolder(), ApprovedFile);
        var expected = File.Exists(approvedPath) ? File.ReadAllText(approvedPath).Replace("\r\n", "\n") : null;
        if (string.Equals(expected, actual, StringComparison.Ordinal))
        {
            return;
        }

        var receivedPath = approvedPath[..^".approved.txt".Length] + ".received.txt";
        File.WriteAllText(receivedPath, actual, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Assert.Fail($"The plugin kit's public surface changed. Compare {receivedPath} with {approvedPath}.");
    }

    private static void Describe(Type type, List<string> lines)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        var header = new StringBuilder($"{Kind(type)} {Name(type)}");
        if (type.BaseType is not null && type.BaseType != typeof(object) && !type.IsValueType)
        {
            header.Append(" : ").Append(Name(type.BaseType));
        }

        var interfaces = type.GetInterfaces().Select(Name).Order(StringComparer.Ordinal).ToList();
        if (interfaces.Count > 0)
        {
            header.Append(" implements ").Append(string.Join(", ", interfaces));
        }

        var attributes = Attributes(type.CustomAttributes);
        if (attributes.Length > 0)
        {
            header.Append(' ').Append(attributes);
        }

        lines.Add(header.ToString());

        var members = new List<string>();
        foreach (var member in type.GetMembers(all))
        {
            switch (member)
            {
                case ConstructorInfo { IsPublic: true } or ConstructorInfo { IsFamily: true } or ConstructorInfo { IsFamilyOrAssembly: true }:
                    members.Add($"  ctor({Parameters(((ConstructorInfo)member).GetParameters())})");
                    break;
                case MethodInfo method when (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly) && !method.IsSpecialName:
                    members.Add($"  {Access(method)}{(method.IsStatic ? "static " : "")}{(method.IsAbstract ? "abstract " : method.IsVirtual && !method.IsFinal ? "virtual " : "")}"
                        + $"{Name(method.ReturnType)} {method.Name}{Generic(method)}({Parameters(method.GetParameters())}){Attributes(method.CustomAttributes, " ")}");
                    break;
                case PropertyInfo property:
                    var getter = property.GetMethod is { } get && (get.IsPublic || get.IsFamily || get.IsFamilyOrAssembly);
                    var setter = property.SetMethod is { } set && (set.IsPublic || set.IsFamily || set.IsFamilyOrAssembly);
                    if (getter || setter)
                    {
                        var accessor = property.GetMethod ?? property.SetMethod!;
                        var init = property.SetMethod?.ReturnParameter.GetRequiredCustomModifiers()
                            .Any(modifier => modifier.FullName == "System.Runtime.CompilerServices.IsExternalInit") == true;
                        members.Add($"  {Access(accessor)}{(accessor.IsStatic ? "static " : "")}property {Name(property.PropertyType)} {property.Name}"
                            + $"{(property.GetIndexParameters().Length > 0 ? $"[{Parameters(property.GetIndexParameters())}]" : "")} "
                            + $"{{ {(getter ? "get; " : "")}{(setter ? (init ? "init; " : "set; ") : "")}}}{Attributes(property.CustomAttributes, " ")}");
                    }

                    break;
                case FieldInfo field when field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly:
                    var value = field.IsLiteral ? $" = {Convert.ToString(field.GetRawConstantValue(), System.Globalization.CultureInfo.InvariantCulture)}" : "";
                    members.Add($"  {(field.IsLiteral ? "const" : field.IsInitOnly ? "readonly field" : "field")} {(field.IsStatic ? "static " : "")}{Name(field.FieldType)} {field.Name}{value}{Attributes(field.CustomAttributes, " ")}");
                    break;
                case EventInfo evt:
                    members.Add($"  event {Name(evt.EventHandlerType!)} {evt.Name}");
                    break;
            }
        }

        lines.AddRange(members.Order(StringComparer.Ordinal));
    }

    private static string Kind(Type type) =>
        type.IsInterface ? "interface"
        : type.IsEnum ? "enum"
        : type.IsValueType ? "struct"
        : type.IsAbstract && type.IsSealed ? "static class"
        : type.IsAbstract ? "abstract class"
        : type.IsSealed ? "sealed class"
        : "class";

    private static string Access(MethodBase method) => method.IsPublic ? "" : "protected ";

    private static string Generic(MethodInfo method) =>
        method.IsGenericMethodDefinition ? $"<{string.Join(", ", method.GetGenericArguments().Select(argument => argument.Name))}>" : "";

    private static string Parameters(ParameterInfo[] parameters) =>
        string.Join(", ", parameters.Select(parameter =>
            $"{Name(parameter.ParameterType)} {parameter.Name}{(parameter.HasDefaultValue ? $" = {parameter.RawDefaultValue ?? "null"}" : "")}"));

    private static string Attributes(IEnumerable<CustomAttributeData> data, string prefix = "")
    {
        // Compiler-generated attributes (nullable flags, iterator state) are noise; the rest are part of the surface.
        var names = data
            .Select(attribute => attribute.AttributeType)
            .Where(type => type.Namespace is null || !type.Namespace.StartsWith("System.Runtime.CompilerServices", StringComparison.Ordinal))
            .Where(type => type.Namespace != "System.Diagnostics" || type.Name != "DebuggerStepThroughAttribute")
            .Select(type => type.FullName!)
            .Order(StringComparer.Ordinal)
            .ToList();
        return names.Count == 0 ? "" : $"{prefix}[{string.Join(", ", names)}]";
    }

    private static string Name(Type type)
    {
        if (type.IsGenericParameter)
        {
            return type.Name;
        }

        if (type.IsArray)
        {
            return Name(type.GetElementType()!) + "[]";
        }

        if (type.IsByRef)
        {
            return "ref " + Name(type.GetElementType()!);
        }

        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return Name(underlying) + "?";
        }

        var text = type.FullName ?? type.Name;
        if (type.IsGenericType)
        {
            var tick = text.IndexOf('`');
            var stem = tick >= 0 ? text[..tick] : text;
            return $"{stem}<{string.Join(", ", type.GetGenericArguments().Select(Name))}>";
        }

        return text;
    }

    private static string FindTestsFolder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found."),
            "tests", "MediaEngine.Application.Tests", "Plugins");
    }
}
