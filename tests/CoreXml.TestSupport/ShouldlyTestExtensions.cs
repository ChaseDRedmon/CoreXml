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

    /// <summary>
    /// Asserts that <paramref name="action"/> throws an exception whose runtime type is
    /// <em>exactly</em> <paramref name="exceptionType"/> (matching xUnit <c>Assert.Throws(Type, Action)</c>).
    /// </summary>
    public static Exception ShouldThrowExact(Type exceptionType, Action action, string? customMessage = null)
    {
        ArgumentNullException.ThrowIfNull(exceptionType);
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            action();
        }
        catch (Exception ex) when (ex.GetType() == exceptionType)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new ShouldAssertException(
                customMessage ?? $"Expected exact exception type {exceptionType.FullName}, but {ex.GetType().FullName} was thrown: {ex.Message}",
                ex);
        }

        throw new ShouldAssertException(
            customMessage ?? $"Expected exact exception type {exceptionType.FullName}, but no exception was thrown.");
    }

    /// <summary>
    /// Asserts that <paramref name="func"/> asynchronously throws an exception whose runtime type is
    /// <em>exactly</em> <paramref name="exceptionType"/> (matching xUnit <c>Assert.ThrowsAsync(Type, Func&lt;Task&gt;)</c>).
    /// </summary>
    public static async Task<Exception> ShouldThrowExactAsync(Type exceptionType, Func<Task> func, string? customMessage = null)
    {
        ArgumentNullException.ThrowIfNull(exceptionType);
        ArgumentNullException.ThrowIfNull(func);
        try
        {
            await func().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex.GetType() == exceptionType)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new ShouldAssertException(
                customMessage ?? $"Expected exact exception type {exceptionType.FullName}, but {ex.GetType().FullName} was thrown: {ex.Message}",
                ex);
        }

        throw new ShouldAssertException(
            customMessage ?? $"Expected exact exception type {exceptionType.FullName}, but no exception was thrown.");
    }

    /// <summary>
    /// Asserts that <paramref name="action"/> throws an exception whose runtime type is
    /// <em>exactly</em> <typeparamref name="TException"/> and whose <see cref="ArgumentException.ParamName"/>
    /// equals <paramref name="paramName"/> (matching xUnit <c>Assert.Throws&lt;T&gt;(string?, Action)</c>).
    /// </summary>
    public static TException ShouldThrowExactParam<TException>(string? paramName, Action action, string? customMessage = null)
        where TException : ArgumentException
    {
        TException ex = ShouldThrowExact<TException>(action, customMessage);
        if (!string.Equals(ex.ParamName, paramName, StringComparison.Ordinal))
        {
            throw new ShouldAssertException(
                customMessage ?? $"Expected {typeof(TException).FullName} with ParamName '{paramName}', but got '{ex.ParamName}'.",
                ex);
        }

        return ex;
    }

    /// <summary>
    /// Asserts that <paramref name="func"/> asynchronously throws an exception whose runtime type is
    /// <em>exactly</em> <typeparamref name="TException"/> and whose <see cref="ArgumentException.ParamName"/>
    /// equals <paramref name="paramName"/> (matching xUnit <c>Assert.ThrowsAsync&lt;T&gt;(string?, Func&lt;Task&gt;)</c>).
    /// </summary>
    public static async Task<TException> ShouldThrowExactParamAsync<TException>(string? paramName, Func<Task> func, string? customMessage = null)
        where TException : ArgumentException
    {
        TException ex = await ShouldThrowExactAsync<TException>(func, customMessage).ConfigureAwait(false);
        if (!string.Equals(ex.ParamName, paramName, StringComparison.Ordinal))
        {
            throw new ShouldAssertException(
                customMessage ?? $"Expected {typeof(TException).FullName} with ParamName '{paramName}', but got '{ex.ParamName}'.",
                ex);
        }

        return ex;
    }

    /// <summary>
    /// Asserts that <paramref name="func"/> asynchronously throws an exception whose runtime type is
    /// <em>exactly</em> <typeparamref name="TException"/> and whose <see cref="ArgumentException.ParamName"/>
    /// equals <paramref name="paramName"/> (matching xUnit <c>Assert.ThrowsAsync&lt;T&gt;(string?, Func&lt;ValueTask&gt;)</c>).
    /// </summary>
    public static async Task<TException> ShouldThrowExactParamValueTaskAsync<TException>(string? paramName, Func<ValueTask> func, string? customMessage = null)
        where TException : ArgumentException
    {
        TException ex = await ShouldThrowExactValueTaskAsync<TException>(func, customMessage).ConfigureAwait(false);
        if (!string.Equals(ex.ParamName, paramName, StringComparison.Ordinal))
        {
            throw new ShouldAssertException(
                customMessage ?? $"Expected {typeof(TException).FullName} with ParamName '{paramName}', but got '{ex.ParamName}'.",
                ex);
        }

        return ex;
    }

    /// <summary>
    /// Asserts that <paramref name="dictionary"/> contains <paramref name="key"/> and returns the associated value
    /// (matching xUnit <c>Assert.Contains(key, dictionary)</c>).
    /// </summary>
    public static TValue ShouldContainKeyAndReturn<TKey, TValue>(this IReadOnlyDictionary<TKey, TValue> dictionary, TKey key, string? customMessage = null)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        if (dictionary.TryGetValue(key, out TValue? value))
        {
            return value;
        }

        throw new ShouldAssertException(
            customMessage ?? $"Expected dictionary to contain key '{key}', but it was not found.");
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
