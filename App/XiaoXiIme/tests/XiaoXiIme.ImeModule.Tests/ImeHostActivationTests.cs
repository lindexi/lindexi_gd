namespace XiaoXiIme.ImeModule.Tests;

public sealed class ImeHostActivationTests
{
    [Fact]
    public async Task FirstInputWaitsForReadinessAndIsSentOnce()
    {
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sends = 0;
        var input = ImeHostActivation.WaitForInputAsync(() => true, () => ready.Task, SendAsync);
        Assert.Equal(0, sends);

        ready.SetResult(true);
        await input;

        Assert.Equal(1, sends);

        Task SendAsync()
        {
            sends++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task InputIsNotSentWhenHostDoesNotBecomeReady()
    {
        var sent = await ImeHostActivation.WaitForInputAsync(() => true, () => Task.FromResult(false), UnexpectedSendAsync);

        Assert.False(sent);
    }

    [Fact]
    public async Task InputIsNotSentWhenSessionChangesDuringStartup()
    {
        var current = true;
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = ImeHostActivation.WaitForInputAsync(() => current, () => ready.Task, UnexpectedSendAsync);

        current = false;
        ready.SetResult(true);

        Assert.False(await input);
    }

    [Fact]
    public async Task InputIsNotReplayedWhenDeliveryTimesOut()
    {
        var sends = 0;
        await Assert.ThrowsAsync<TimeoutException>(() =>
            ImeHostActivation.WaitForInputAsync(() => true, () => Task.FromResult(true), SendAsync));

        Assert.Equal(1, sends);

        Task SendAsync()
        {
            sends++;
            return Task.FromException(new TimeoutException());
        }
    }

    private static Task UnexpectedSendAsync() => throw new InvalidOperationException("Input should not be sent.");
}
