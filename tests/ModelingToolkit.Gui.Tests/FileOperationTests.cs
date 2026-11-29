using ModelingToolkit.Gui.ViewModels;

namespace ModelingToolkit.Gui.Tests;

public sealed class FileOperationTests
{
    [Fact]
    public async Task Closing_cancels_a_reading_and_waits_for_a_writing_to_end()
    {
        var operation = new FileOperation();
        var busy = new List<bool>();
        operation.BusyChanged += (_, _) => busy.Add(operation.IsBusy);

        FileOperation.Running reading = operation.Begin(saving: false);
        Task idle = operation.WhenIdleAsync();
        Assert.True(reading.Token.IsCancellationRequested);
        Assert.False(idle.IsCompleted);
        reading.Dispose();
        await idle;

        using (FileOperation.Running writing = operation.Begin(saving: true))
        {
            idle = operation.WhenIdleAsync();
            Assert.False(writing.Token.IsCancellationRequested);
            Assert.False(idle.IsCompleted);
        }
        await idle;
        Assert.Equal([true, false, true, false], busy);
        Assert.False(operation.IsBusy);
    }
}
