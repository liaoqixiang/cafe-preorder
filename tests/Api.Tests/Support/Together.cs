namespace Api.Tests.Support;

/// <summary>
/// Runs work on several thread-pool tasks and releases them at the same moment, once every one of them is
/// running. No delay stands in for "probably all started": the release waits until each task has checked in.
/// </summary>
public static class Together
{
    public static async Task<T[]> RunAsync<T>(int count, Func<int, Task<T>> work)
    {
        var ready = 0;
        var allReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, count).Select(i => Task.Run(async () =>
        {
            if (Interlocked.Increment(ref ready) == count) allReady.SetResult();
            await go.Task;
            return await work(i);
        })).ToArray();

        await allReady.Task.WaitAsync(TimeSpan.FromSeconds(30));
        go.SetResult();
        return await Task.WhenAll(tasks);
    }
}
