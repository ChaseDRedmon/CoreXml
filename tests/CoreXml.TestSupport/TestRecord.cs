namespace CoreXml.TestSupport;

/// <summary>
/// Exception-recording helpers matching xUnit's <c>Record.Exception*</c> semantics for NUnit tests.
/// </summary>
public static class TestRecord
{
    public static Exception? Exception(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            action();
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    public static async Task<Exception?> ExceptionAsync(Func<Task> func)
    {
        ArgumentNullException.ThrowIfNull(func);
        try
        {
            await func().ConfigureAwait(false);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    public static async Task<Exception?> ExceptionValueTaskAsync(Func<ValueTask> func)
    {
        ArgumentNullException.ThrowIfNull(func);
        try
        {
            await func().ConfigureAwait(false);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }
}
