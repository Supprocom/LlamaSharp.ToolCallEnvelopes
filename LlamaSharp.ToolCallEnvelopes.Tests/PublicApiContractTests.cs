using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class PublicApiContractTests
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    [Test]
    public void PublicApiSurface_MatchesPublicApiTxt()
    {
        var expected = File.ReadAllLines(Path.Combine(
            RepositoryDocumentationTests.RepositoryRoot(),
            "LlamaSharp.ToolCallEnvelopes.Tests",
            "PublicApi.txt"));
        var actual = DescribePublicSurface();

        var missing = expected.Except(actual, StringComparer.Ordinal).Select(line => $"- {line}");
        var added = actual.Except(expected, StringComparer.Ordinal).Select(line => $"+ {line}");
        var differences = missing.Concat(added).ToArray();

        if (differences.Length > 0)
        {
            Assert.Fail(
                "A removed or changed line breaks users. A new line can break them too, for "
                + "example a new member of an interface they implement; once it is intended, add "
                + "it to PublicApi.txt. Lines missing from the library (-) and new lines (+):"
                + Environment.NewLine + string.Join(Environment.NewLine, differences));
        }
    }

    private static string[] DescribePublicSurface() =>
        typeof(ToolEnvelopePlan).Assembly.GetTypes()
            .Where(IsVisible)
            .OrderBy(Name, StringComparer.Ordinal)
            .SelectMany(DescribeType)
            .ToArray();

    private static bool IsVisible(Type type) =>
        type.IsPublic
        || (type.DeclaringType is { } outer
            && IsVisible(outer)
            && (type.IsNestedPublic
                || (!outer.IsSealed && (type.IsNestedFamily || type.IsNestedFamORAssem))));

    private static IEnumerable<string> DescribeType(Type type)
    {
        var name = Name(type);
        var underlying = type.IsEnum ? $" : {Display(Enum.GetUnderlyingType(type))}" : string.Empty;
        yield return $"{TypeKind(type)} {name}{underlying}";

        if (type.IsEnum)
        {
            foreach (var value in Enum.GetValues(type))
            {
                var number = ((Enum)value).ToString("D");
                yield return $"{name}: {value} = {number}";
            }

            yield break;
        }

        if (type.IsSubclassOf(typeof(MulticastDelegate)))
        {
            yield return $"{name}: {DescribeMethod(type.GetMethod("Invoke")!)}";
            yield break;
        }

        if (type.BaseType is { } parent && parent != typeof(object) && parent != typeof(ValueType))
            yield return $"{name}: base {Display(parent)}";
        foreach (var contract in type.GetInterfaces().Select(item => Display(item))
                     .Order(StringComparer.Ordinal))
        {
            yield return $"{name}: implements {contract}";
        }

        var members = type.GetFields(Declared).Select(DescribeField)
            .Concat(type.GetConstructors(Declared).Select(DescribeConstructor))
            .Concat(type.GetProperties(Declared).Select(DescribeProperty))
            .Concat(type.GetEvents(Declared).Select(DescribeEvent))
            .Concat(type.GetMethods(Declared).Where(IsListed).Select(DescribeListedMethod))
            .OfType<string>()
            .Order(StringComparer.Ordinal);
        foreach (var member in members)
            yield return $"{name}: {member}";
    }

    // Each member description is null when users cannot reach the member.
    private static string? Access(MethodBase? method) =>
        method is null ? null
        : method.IsPublic ? string.Empty
        : !method.DeclaringType!.IsSealed && (method.IsFamily || method.IsFamilyOrAssembly)
            ? "protected "
        : null;

    private static string? DescribeField(FieldInfo field)
    {
        var access = field.IsPublic ? string.Empty
            : !field.DeclaringType!.IsSealed && (field.IsFamily || field.IsFamilyOrAssembly)
                ? "protected "
                : null;
        if (access is null)
            return null;

        var kind = field.IsLiteral ? "const "
            : (field.IsStatic ? "static " : string.Empty)
              + (field.IsInitOnly ? "readonly " : string.Empty);
        var value = field.IsLiteral
            ? $" = {Literal(field.GetRawConstantValue(), field.FieldType)}"
            : string.Empty;
        var type = Display(field.FieldType, new NullabilityInfoContext().Create(field));
        return $"{access}{kind}{type} {field.Name}{value}";
    }

    private static string? DescribeConstructor(ConstructorInfo constructor) =>
        !constructor.IsStatic && Access(constructor) is { } access
            ? $"{access}constructor({DescribeParameters(constructor.GetParameters())})"
            : null;

    private static string? DescribeProperty(PropertyInfo property)
    {
        var getter = Access(property.GetMethod);
        var setter = Access(property.SetMethod);
        if (getter is null && setter is null)
            return null;

        var access = getter is "" || setter is "" ? string.Empty : "protected ";
        var accessors = new List<string>();
        if (getter is not null)
            accessors.Add($"{(getter == access ? string.Empty : getter)}get;");
        var isInit = property.SetMethod?.ReturnParameter.GetRequiredCustomModifiers()
            .Contains(typeof(IsExternalInit)) == true;
        if (setter is not null)
        {
            accessors.Add(
                $"{(setter == access ? string.Empty : setter)}{(isInit ? "init;" : "set;")}");
        }

        var accessor = (property.GetMethod ?? property.SetMethod)!;
        var type = Display(
            property.PropertyType,
            new NullabilityInfoContext().Create(property));
        var index = property.GetIndexParameters();
        var indexer = index.Length == 0 ? string.Empty : $"[{DescribeParameters(index)}]";
        return $"{access}{(accessor.IsStatic ? "static " : string.Empty)}{type} "
               + $"{property.Name}{indexer} {{ {string.Join(' ', accessors)} }}"
               + DefaultValue(property, setter is not null);
    }

    // What an options object holds until the caller sets it, and what a shared instance holds.
    private static string DefaultValue(PropertyInfo property, bool settable)
    {
        var owner = property.DeclaringType!;
        var isStatic = (property.GetMethod ?? property.SetMethod)!.IsStatic;
        if (isStatic)
        {
            return property.PropertyType == owner && owner == typeof(ToolEnvelopeLimits)
                ? $" = {Literal(property.GetValue(null), property.PropertyType)}"
                : string.Empty;
        }

        return settable && !owner.IsAbstract && owner.GetConstructor(Type.EmptyTypes) is not null
            ? $" = {Literal(property.GetValue(Activator.CreateInstance(owner)), property.PropertyType)}"
            : string.Empty;
    }

    private static string? DescribeEvent(EventInfo member) =>
        Access(member.AddMethod) is { } access
            ? $"{access}event {Display(member.EventHandlerType!)} {member.Name}"
            : null;

    // Accessors are listed with their property or event, and record plumbing with the type kind.
    private static bool IsListed(MethodInfo method) =>
        (!method.IsSpecialName || method.Name.StartsWith("op_", StringComparison.Ordinal))
        && !(method.IsDefined(typeof(CompilerGeneratedAttribute))
             && method.Name is nameof(Equals) or nameof(GetHashCode) or nameof(ToString)
                 or "PrintMembers" or "<Clone>$");

    private static string? DescribeListedMethod(MethodInfo method) =>
        Access(method) is { } access ? access + DescribeMethod(method) : null;

    private static string DescribeMethod(MethodInfo method)
    {
        var returns = Display(
            method.ReturnType,
            new NullabilityInfoContext().Create(method.ReturnParameter));
        var generics = method.IsGenericMethod
            ? $"<{string.Join(", ", method.GetGenericArguments().Select(type => type.Name))}>"
            : string.Empty;
        return $"{(method.IsStatic ? "static " : string.Empty)}{returns} {method.Name}{generics}"
               + $"({DescribeParameters(method.GetParameters())})";
    }

    private static string DescribeParameters(IEnumerable<ParameterInfo> parameters) =>
        string.Join(", ", parameters.Select(DescribeParameter));

    private static string DescribeParameter(ParameterInfo parameter)
    {
        var type = parameter.ParameterType;
        var modifier = parameter.IsDefined(typeof(ParamArrayAttribute)) ? "params "
            : !type.IsByRef ? string.Empty
            : parameter.IsOut ? "out "
            : parameter.IsIn ? "in "
            : "ref ";
        var when = parameter.GetCustomAttribute<NotNullWhenAttribute>() is { } attribute
            ? $"[NotNullWhen({Literal(attribute.ReturnValue, typeof(bool))})] "
            : string.Empty;
        var value = parameter.HasDefaultValue
            ? $" = {Literal(parameter.DefaultValue, type)}"
            : string.Empty;
        return when + modifier
                    + Display(type, new NullabilityInfoContext().Create(parameter))
                    + $" {parameter.Name}{value}";
    }

    private static string Literal(object? value, Type type)
    {
        if (value is null)
        {
            return type.IsValueType && Nullable.GetUnderlyingType(type) is null
                ? "default"
                : "null";
        }

        var declared = Nullable.GetUnderlyingType(type) ?? type;
        if (declared.IsEnum)
            return $"{Name(declared)}.{Enum.ToObject(declared, value)}";

        return value switch
        {
            string text => $"\"{text}\"",
            System.Collections.ICollection { Count: 0 } => "[]",
            bool flag => flag ? "true" : "false",
            ToolChoice choice => $"ToolChoice.{choice}",
            ToolEnvelopeLimits limits when limits == new ToolEnvelopeLimits() => "new()",
            IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()!,
        };
    }

    private static string TypeKind(Type type) =>
        type.IsEnum ? "enum"
        : type.IsInterface ? "interface"
        : type.IsSubclassOf(typeof(MulticastDelegate)) ? "delegate"
        : (type.IsAbstract && type.IsSealed ? "static "
              : type.IsAbstract ? "abstract "
              : type.IsSealed && !type.IsValueType ? "sealed "
              : string.Empty)
          + (type.GetMethod("<Clone>$") is not null ? "record"
              : type.IsValueType ? "struct"
              : "class");

    private static string Name(Type type) =>
        (type.FullName ?? type.Name)
        .Replace($"{nameof(LlamaSharp)}.{nameof(ToolCallEnvelopes)}.", string.Empty)
        .Split('`')[0]
        .Replace('+', '.');

    private static string Display(Type type, NullabilityInfo? nullability = null)
    {
        if (type.IsByRef)
            return Display(type.GetElementType()!, nullability);
        if (Nullable.GetUnderlyingType(type) is { } underlying)
            return Display(underlying) + "?";

        var text = type == typeof(void) ? "void"
            : type == typeof(bool) ? "bool"
            : type == typeof(int) ? "int"
            : type == typeof(string) ? "string"
            : type == typeof(object) ? "object"
            : type.IsGenericParameter ? type.Name
            : type.IsArray
                ? Display(type.GetElementType()!, nullability?.ElementType) + "[]"
            : type.IsGenericType
                ? Name(type.GetGenericTypeDefinition())
                  + "<"
                  + string.Join(", ", type.GetGenericArguments().Select((argument, index) =>
                      Display(argument, nullability?.GenericTypeArguments[index])))
                  + ">"
            : Name(type);
        if (nullability is null || type.IsValueType)
            return text;

        // The two states differ only under attributes such as AllowNull or MaybeNull.
        var read = nullability.ReadState;
        var write = nullability.WriteState;
        if (read != write && read != NullabilityState.Unknown && write != NullabilityState.Unknown)
            return $"{text} (read {read}, write {write})";
        return read == NullabilityState.Nullable || write == NullabilityState.Nullable
            ? text + "?"
            : text;
    }
}
