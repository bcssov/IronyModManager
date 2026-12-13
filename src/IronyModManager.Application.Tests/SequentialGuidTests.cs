using System;
using System.Linq;
using System.Threading.Tasks;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

public sealed class SequentialGuidTests
{
    private sealed class Clock : TimeProvider
    {
        public long Milliseconds { get; set; } = 123456789;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Milliseconds);
    }

    [Fact]
    public void Logical_time_and_counter_stay_ordered_when_the_clock_stalls_or_reverses()
    {
        var clock = new Clock();
        var generator = new SequentialGuidGenerator(clock);
        var previous = generator.Next();
        Assert.StartsWith(clock.Milliseconds.ToString("x12"), previous.ToString("N"));
        Assert.Equal(8, previous.Version);
        Assert.Contains(previous.ToString("N")[16], "89ab");
        clock.Milliseconds--;
        for (var i = 0; i < 10000; i++)
        {
            var next = generator.Next();
            Assert.True(previous.CompareTo(next) < 0);
            previous = next;
        }
        clock.Milliseconds += 2;
        var current = generator.Next();
        Assert.StartsWith(clock.Milliseconds.ToString("x12"), current.ToString("N"));
        Assert.True(previous.CompareTo(current) < 0);
    }

    [Fact]
    public void Concurrent_callers_share_one_sequence_at_a_fixed_time()
    {
        var generator = new SequentialGuidGenerator(new Clock());
        var values = new Guid[20000];
        Parallel.For(0, values.Length, i => values[i] = generator.Next());
        Assert.Equal(values.Length, values.Distinct().Count());
    }
}
