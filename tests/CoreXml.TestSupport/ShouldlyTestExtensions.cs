using Shouldly;

namespace CoreXml.TestSupport;

/// <summary>
/// Shouldly helpers preserving strict xUnit semantics where needed (exact exception type matching
/// and ref-struct <see cref="ReadOnlySpan{T}"/> assertions).
/// </summary>
public static class ShouldlyTestExtensions
{
    /// <summary>
    /// Asserts that <paramref name="action"/> throws an exception whose runtime type is
    /// <em>exactly</em> <typeparamref name="TException"/> (matching xUnit <c>Assert.Throws&lt;T&gt;</c>).
    /// </summary>
    public static TException ShouldThrowExact<TException>(Action action, string? customMessage = null)
        where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            action();
        }
        catch (Exception ex) when (ex.GetType() == typeof(TException))
        {
            return (TException)ex;
        }
        catch (Exception ex)
        {
            throw new ShouldAssertException(
                customMessage ?? $"Expected exact exception type {typeof(TException).FullName}, but {ex.GetType().FullName} was thrown: {ex.Message}",
                ex);
        }

        throw new ShouldAssertException(
            customMessage ?? $"Expected exact exception type {typeof(TException).FullName}, but no exception was thrown.");
    }

    /// <summary>
    /// Asserts that <paramref name="func"/> asynchronously throws an exception whose runtime type is
    /// <em>exactly</em> <typeparamref name="TException"/> (matching xUnit <c>Assert.ThrowsAsync&lt;T&gt;</c>).
    /// </summary>
    public static async Task<TException> ShouldThrowExactAsync<TException>(Func<Task> func, string? customMessage = null)
        where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(func);
        try
        {
            await func().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex.GetType() == typeof(TException))
        {
            return (TException)ex;
        }
        catch (Exception ex)
        {
            throw new ShouldAssertException(
                customMessage ?? $"Expected exact exception type {typeof(TException).FullName}, but {ex.GetType().FullName} was thrown: {ex.Message}",
                ex);
        }

        throw new ShouldAssertException(
            customMessage ?? $"Expected exact exception type {typeof(TException).FullName}, but no exception was thrown.");
    }

    /// <summary>
    /// Asserts that <paramref name="func"/> asynchronously throws an exception whose runtime type is
    /// <em>exactly</em> <typeparamref name="TException"/> (matching xUnit <c>Assert.ThrowsAsync&lt;T&gt;</c>).
    /// Uses a distinct name from <see cref="ShouldThrowExactAsync{TException}"/> so <c>async () =&gt; ...</c>
    /// lambdas remain unambiguous.
    /// </summary>
    public static async Task<TException> ShouldThrowExactValueTaskAsync<TException>(Func<ValueTask> func, string? customMessage = null)
        where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(func);
        try
        {
            await func().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex.GetType() == typeof(TException))
        {
            return (TException)ex;
        }
        catch (Exception ex)
        {
            throw new ShouldAssertException(
                customMessage ?? $"Expected exact exception type {typeof(TException).FullName}, but {ex.GetType().FullName} was thrown: {ex.Message}",
                ex);
        }

        throw new ShouldAssertException(
            customMessage ?? $"Expected exact exception type {typeof(TException).FullName}, but no exception was thrown.");
    }

    public static void ShouldEqualBytes(this ReadOnlySpan<byte> actual, ReadOnlySpan<byte> expected) =>
        actual.ToArray().ShouldBe(expected.ToArray());

    public static void ShouldEqualBytes(this Span<byte> actual, ReadOnlySpan<byte> expected) =>
        actual.ToArray().ShouldBe(expected.ToArray());

    public static void ShouldEqualChars(this ReadOnlySpan<char> actual, ReadOnlySpan<char> expected) =>
        new string(actual).ShouldBe(new string(expected));

    public static void ShouldBeEmptyBytes(this ReadOnlySpan<byte> actual) =>
        actual.IsEmpty.ShouldBeTrue();

    public static void ShouldBeEmptyChars(this ReadOnlySpan<char> actual) =>
        actual.IsEmpty.ShouldBeTrue();

    public static void ShouldAllMatch<T>(this IEnumerable<T> source, Action<T> assertion)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(assertion);

        List<string>? failures = null;
        int index = 0;
        int total = 0;
        foreach (T item in source)
        {
            total++;
            try
            {
                assertion(item);
            }
            catch (Exception ex)
            {
                failures ??= [];
                failures.Add($"[{index}]: {item} -> {ex.GetType().Name}: {ex.Message}");
            }

            index++;
        }

        if (failures is not null)
        {
            throw new ShouldAssertException(
                $"ShouldAllMatch failed for {failures.Count} of {total} item(s):{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        }
    }
}
