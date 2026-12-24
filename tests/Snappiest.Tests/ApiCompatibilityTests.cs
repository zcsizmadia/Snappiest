using System.Reflection;

namespace Snappiest.Tests;

/// <summary>
/// Every public type and member of the referenced Snappier package must exist in Snappiest with the same signature,
/// so migrating stays a change of namespace. Snappiest may have more. If a Snappier update fails here, add the new API.
/// </summary>
public class ApiCompatibilityTests
{
    private const BindingFlags PublicMembers = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

    public static IEnumerable<string> SnappierTypes() =>
        typeof(Snappier.Snappy).Assembly.GetExportedTypes().Select(type => type.FullName!);

    [Test]
    public async Task SnappierTypes_IncludesTheKnownTypes()
    {
        await Assert.That(SnappierTypes()).Contains("Snappier.Snappy");
        await Assert.That(SnappierTypes()).Contains("Snappier.SnappyStream");
        await Assert.That(SnappierTypes()).Contains("Snappier.SnappyDecompressionOptions");
    }

    [Test]
    [MethodDataSource(nameof(SnappierTypes))]
    public async Task Type_HasEverySnappierMember(string snappierName)
    {
        Type theirs = typeof(Snappier.Snappy).Assembly.GetType(snappierName, throwOnError: true)!;
        Type? ours = typeof(Snappy).Assembly.GetType(Normalize(snappierName));

        await Assert.That(ours).IsNotNull().Because($"{snappierName} has no counterpart");
        await Assert.That(ours!.IsPublic).IsTrue();

        string[] missing = [.. Describe(theirs).Except(Describe(ours))];
        await Assert.That(missing).IsEmpty().Because(string.Join(Environment.NewLine, missing));
    }

    private static IEnumerable<string> Describe(Type type)
    {
        yield return $"kind: value type {type.IsValueType}, abstract {type.IsAbstract}, sealed {type.IsSealed}";
        yield return $"base: {Normalize(type.BaseType?.ToString())}";

        foreach (Type contract in type.GetInterfaces())
        {
            yield return $"interface: {Normalize(contract.ToString())}";
        }

        foreach (ConstructorInfo constructor in type.GetConstructors(PublicMembers))
        {
            yield return $"constructor({Parameters(constructor)})";
        }

        // Includes property and event accessors; the modifiers tell init from set
        foreach (MethodInfo method in type.GetMethods(PublicMembers))
        {
            string modifiers = string.Join(' ', method.ReturnParameter.GetRequiredCustomModifiers().Select(m => m.Name));
            yield return $"{(method.IsStatic ? "static " : "")}{Normalize(method.ReturnType.ToString())} {modifiers} "
                + $"{method.Name}`{method.GetGenericArguments().Length}({Parameters(method)})";
        }

        foreach (FieldInfo field in type.GetFields(PublicMembers))
        {
            yield return $"field: {Normalize(field.FieldType.ToString())} {field.Name}";
        }
    }

    private static string Parameters(MethodBase method) =>
        string.Join(", ", method.GetParameters().Select(parameter =>
            $"{(parameter.IsOut ? "out " : parameter.IsIn ? "in " : "")}{Normalize(parameter.ParameterType.ToString())} {parameter.Name}"
            + (parameter.HasDefaultValue ? $" = {parameter.RawDefaultValue ?? "null"}" : "")));

    private static string Normalize(string? name) =>
        (name ?? "none").Replace("Snappier.", "Snappiest.", StringComparison.Ordinal);
}
