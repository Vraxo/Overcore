// Minimal test/assertion adapters for the optional SDK-free subset, NOT replacements for the real packages.
using System.Collections;
using System.Reflection;

namespace Xunit
{
    [AttributeUsage(AttributeTargets.Method)] public sealed class FactAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.Method)] public sealed class TheoryAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class InlineDataAttribute(params object?[] data) : Attribute { public object?[] Data { get; } = data; }
    public static class Assert
    {
        public static void True(bool actual) { if (!actual) throw new Exception("Expected true."); }
        public static void False(bool actual) { if (actual) throw new Exception("Expected false."); }
        public static void Null(object? actual) { if (actual is not null) throw new Exception("Expected null, got " + actual); }
        public static void NotSame(object? first, object? second) { if (ReferenceEquals(first, second)) throw new Exception("Expected distinct instances."); }
        public static void Equal<T>(T expected, T actual)
        {
            if (expected is IEnumerable e && actual is IEnumerable a && expected is not string)
            {
                object?[] left = e.Cast<object?>().ToArray(), right = a.Cast<object?>().ToArray();
                if (!left.SequenceEqual(right)) throw new Exception($"Sequences differ: [{string.Join(", ", left)}] != [{string.Join(", ", right)}]");
            }
            else if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}");
        }
        public static TException Throws<TException>(Action action) where TException : Exception
        {
            try { action(); } catch (TException exception) { return exception; }
            throw new Exception("Expected exception: " + typeof(TException).Name);
        }
        public static void Empty(IEnumerable values) { if (values.Cast<object>().Any()) throw new Exception("Expected empty collection."); }
        public static void Single(IEnumerable values) { if (values.Cast<object>().Count() != 1) throw new Exception("Expected single element."); }
        public static void DoesNotContain(string part, string text) { if (text.Contains(part, StringComparison.Ordinal)) throw new Exception("Unexpected text: " + part); }
    }
}
namespace AwesomeAssertions
{
    public static class AssertionExtensions
    {
        public static Checks<T> Should<T>(this T value) => new(value);
    }
    public sealed class Checks<T>(T actual)
    {
        public void Be(object? expected, string because = "") => Xunit.Assert.Equal(expected, actual);
        public void BeTrue(string because = "") => Xunit.Assert.Equal<object?>(true, actual);
        public void BeFalse(string because = "") => Xunit.Assert.Equal<object?>(false, actual);
        public void BeNull(string because = "") => Xunit.Assert.Null(actual);
        public void BeSameAs(object expected, string because = "") => Xunit.Assert.True(ReferenceEquals(expected, actual));
        public void BeApproximately(double expected, double tolerance) => Xunit.Assert.True(Math.Abs(Convert.ToDouble(actual) - expected) <= tolerance);
        public void Contain(string part) => Xunit.Assert.True(actual is string text && text.Contains(part, StringComparison.Ordinal));
        public void BeEmpty(string because = "") => Xunit.Assert.Empty((IEnumerable)(object)actual!);
        public SingleResult ContainSingle() { Xunit.Assert.Single((IEnumerable)(object)actual!); return new(((IEnumerable)(object)actual!).Cast<object?>().Single()); }
        public void Equal<TItem>(params TItem[] expected) => Equal((IEnumerable<TItem>)expected, "");
        public void Equal<TItem>(IEnumerable<TItem> expected, string because) =>
            Xunit.Assert.Equal(expected.Cast<object?>().ToArray(), ((IEnumerable)(object)actual!).Cast<object?>().ToArray());
        public TException Throw<TException>() where TException : Exception => Xunit.Assert.Throws<TException>((Action)(object)actual!);
    }
    public sealed record SingleResult(object? Which);
}
namespace OvercoreInputValidation
{
    public static class Harness
    {
        public static int Failures { get; private set; }
        public static string Run(bool reverse = false)
        {
            int passed = 0; List<string> failures = [];
            Overcore.Core.Logging.Logger.WriteToConsole = false;
            var methods = typeof(Harness).Assembly.GetTypes()
                .Where(type => type.Namespace is "Overcore.Tests.InputActions" or "Overcore.Tests.Input" or "Overcore.Tests.UI" or "OvercoreEditorSession.Tests")
                .SelectMany(type => type.GetMethods().Where(method => method.GetCustomAttribute<Xunit.FactAttribute>() is not null
                    || method.GetCustomAttribute<Xunit.TheoryAttribute>() is not null))
                .OrderBy(method => method.DeclaringType!.FullName).ThenBy(method => method.Name).ToArray();
            foreach (MethodInfo method in reverse ? methods.Reverse() : methods)
            {
                object?[][] cases = method.GetCustomAttribute<Xunit.TheoryAttribute>() is null
                    ? [Array.Empty<object?>()] : method.GetCustomAttributes<Xunit.InlineDataAttribute>().Select(item => item.Data).ToArray();
                foreach (object?[] data in cases)
                {
                    object? test = null;
                    try { test = Activator.CreateInstance(method.DeclaringType!); method.Invoke(test, data); passed++; }
                    catch (Exception exception) { failures.Add(method.DeclaringType!.Name + "." + method.Name + ": " + (exception.InnerException ?? exception)); }
                    finally { (test as IDisposable)?.Dispose(); }
                }
            }
            Failures = failures.Count;
            return $"Isolated input/UI/protocol cases: {passed} passed, {failures.Count} failed\n" + string.Join("\n", failures);
        }
    }
}
