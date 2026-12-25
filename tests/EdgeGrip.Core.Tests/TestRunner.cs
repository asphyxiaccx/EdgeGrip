using System.Diagnostics;
using System.Reflection;

namespace EdgeGrip.Core.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestFactAttribute : Attribute;

public sealed class AssertionException : Exception
{
    public AssertionException(string message) : base(message) { }
}

public static class Assert
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition)
        {
            throw new AssertionException(message ?? "Expected condition to be true, but was false.");
        }
    }

    public static void False(bool condition, string? message = null)
    {
        if (condition)
        {
            throw new AssertionException(message ?? "Expected condition to be false, but was true.");
        }
    }

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new AssertionException(message ?? $"Expected <{expected}>, but got <{actual}>.");
        }
    }

    public static void NotEqual<T>(T notExpected, T actual, string? message = null)
    {
        if (EqualityComparer<T>.Default.Equals(notExpected, actual))
        {
            throw new AssertionException(message ?? $"Expected value not equal to <{notExpected}>.");
        }
    }

    public static void Null(object? value, string? message = null)
    {
        if (value is not null)
        {
            throw new AssertionException(message ?? $"Expected null, but got <{value}>.");
        }
    }

    public static void NotNull(object? value, string? message = null)
    {
        if (value is null)
        {
            throw new AssertionException(message ?? "Expected non-null value, but got null.");
        }
    }

    public static void Near(double expected, double actual, double tolerance = 1e-6, string? message = null)
    {
        if (Math.Abs(expected - actual) > tolerance)
        {
            throw new AssertionException(
                message ?? $"Expected <{actual}> to be within {tolerance} of <{expected}>.");
        }
    }

    public static void InRange(int value, int minInclusive, int maxInclusive, string? message = null)
    {
        if (value < minInclusive || value > maxInclusive)
        {
            throw new AssertionException(
                message ?? $"Expected <{value}> to be in range [{minInclusive}, {maxInclusive}].");
        }
    }
}

internal static class Program
{
    private static int Main()
    {
        Stopwatch totalSw = Stopwatch.StartNew();
        Assembly asm = Assembly.GetExecutingAssembly();

        List<(Type Type, MethodInfo Method)> tests = asm
            .GetTypes()
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .SelectMany(t => t
                .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
                .Where(m => m.GetCustomAttribute<TestFactAttribute>() is not null)
                .OrderBy(m => m.Name, StringComparer.Ordinal)
                .Select(m => (t, m)))
            .ToList();

        if (tests.Count == 0)
        {
            Console.Error.WriteLine("ERROR: No [TestFact] methods discovered.");
            return 1;
        }

        int passed = 0;
        int failed = 0;

        foreach (var (type, method) in tests)
        {
            string fullName = $"{type.Name}.{method.Name}";
            try
            {
                object? instance = method.IsStatic ? null : Activator.CreateInstance(type);
                method.Invoke(instance, null);
                passed++;
                Console.WriteLine($"  [PASS] {fullName}");
            }
            catch (TargetInvocationException tie) when (tie.InnerException is not null)
            {
                failed++;
                Console.Error.WriteLine($"  [FAIL] {fullName}: {tie.InnerException.Message}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"  [FAIL] {fullName}: {ex.Message}");
            }
        }

        totalSw.Stop();
        Console.WriteLine();
        Console.WriteLine($"EdgeGrip.Core.Tests: {passed} passed, {failed} failed, {tests.Count} total ({totalSw.ElapsedMilliseconds} ms)");
        return failed == 0 ? 0 : 1;
    }
}
