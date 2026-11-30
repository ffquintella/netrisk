using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Notifications;
using Model;
using Model.Messages;
using Xunit;

namespace GUIClient.Tests.Notifications;

public class NotificationItemTest
{
    private static Message Msg(int status, MessageType type, string? text = "hello") => new()
    {
        Id = 7,
        CreatedAt = new DateTime(2026, 10, 17, 4, 30, 15),
        Message1 = text,
        Status = status,
        Type = (int)type
    };

    [Fact]
    public void ReadStatusMapsToRead()
    {
        var item = NotificationItem.From(Msg((int)IntStatus.Read, MessageType.Information));

        Assert.True(item.IsRead);
        Assert.False(item.IsUnread);
    }

    [Theory]
    [InlineData((int)IntStatus.New)]
    [InlineData(0)]
    public void AnyOtherStatusIsUnread(int status)
    {
        Assert.True(NotificationItem.From(Msg(status, MessageType.Information)).IsUnread);
    }

    [Fact]
    public void NullStatusIsUnread()
    {
        var message = Msg(0, MessageType.Information);
        message.Status = null;

        Assert.True(NotificationItem.From(message).IsUnread);
    }

    [Theory]
    [InlineData(MessageType.Information, false, false)]
    [InlineData(MessageType.Warning, true, false)]
    [InlineData(MessageType.Error, false, true)]
    public void TypeMapsToSeverityFlags(MessageType type, bool warning, bool error)
    {
        var item = NotificationItem.From(Msg(1, type));

        Assert.Equal(warning, item.IsWarning);
        Assert.Equal(error, item.IsError);
    }

    [Fact]
    public void NullTextBecomesEmptyAndDateUsesTheGivenCulture()
    {
        var item = NotificationItem.From(Msg(1, MessageType.Information, text: null), new CultureInfo("pt-BR"));

        Assert.Equal(string.Empty, item.Text);
        Assert.Equal(new DateTime(2026, 10, 17, 4, 30, 15).ToString("G", new CultureInfo("pt-BR")), item.CreatedAt);
        Assert.Equal(7, item.Id);
    }
}

public class NotificationBatchTest
{
    [Fact]
    public async Task EveryIdIsProcessedOnce()
    {
        var seen = new ConcurrentBag<int>();

        var result = await NotificationBatch.RunAsync(new[] { 1, 2, 3, 3, 4 }, id => { seen.Add(id); return Task.CompletedTask; });

        Assert.Equal(4, result.Succeeded);
        Assert.Empty(result.Failed);
        Assert.Equal(new[] { 1, 2, 3, 4 }, seen.OrderBy(i => i));
    }

    [Fact]
    public async Task AFailureIsReportedAndDoesNotStopTheRest()
    {
        var result = await NotificationBatch.RunAsync(
            new[] { 1, 2, 3, 4, 5 },
            id => id is 2 or 4 ? throw new InvalidOperationException("boom") : Task.CompletedTask);

        Assert.Equal(3, result.Succeeded);
        Assert.Equal(new[] { 2, 4 }, result.Failed);
    }

    [Fact]
    public async Task EmptyInputIsANoOp()
    {
        var result = await NotificationBatch.RunAsync(Array.Empty<int>(), _ => throw new InvalidOperationException());

        Assert.Equal(0, result.Succeeded);
        Assert.Empty(result.Failed);
    }

    [Fact]
    public async Task ParallelismIsBounded()
    {
        var running = 0;
        var peak = 0;

        await NotificationBatch.RunAsync(Enumerable.Range(1, 20), async _ =>
        {
            var now = System.Threading.Interlocked.Increment(ref running);
            int seen;
            while (now > (seen = peak)) System.Threading.Interlocked.CompareExchange(ref peak, now, seen);
            await Task.Delay(10);
            System.Threading.Interlocked.Decrement(ref running);
        }, maxParallelism: 3);

        Assert.InRange(peak, 1, 3);
    }

    [Fact]
    public async Task NonPositiveParallelismIsRejected()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => NotificationBatch.RunAsync(new[] { 1 }, _ => Task.CompletedTask, maxParallelism: 0));
    }
}
