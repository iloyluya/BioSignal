using BioSignal.Api.Domain;
using BioSignal.Api.Metrics;
using BioSignal.Api.Signal;

namespace BioSignal.Tests;

public class SequenceAndMetricsTests
{
    [Fact]
    public void Tracker_ClassifiesInOrderGapLateDuplicateAndTooOld()
    {
        var t = new SequenceTracker();
        Assert.Equal(SequenceResult.InOrder, t.Observe(1, out _));
        Assert.Equal(SequenceResult.InOrder, t.Observe(2, out _));
        Assert.Equal(SequenceResult.Gap, t.Observe(5, out var gap));
        Assert.Equal(2, gap);                                      // 3 ve 4 eksik
        Assert.Equal(SequenceResult.Late, t.Observe(3, out _));    // sonradan geldi
        Assert.Equal(SequenceResult.Duplicate, t.Observe(3, out _));
        Assert.Equal(SequenceResult.Duplicate, t.Observe(5, out _));
        Assert.Equal(SequenceResult.InOrder, t.Observe(6, out _));

        Assert.Equal(2, t.MissingDetected);
        Assert.Equal(1, t.Recovered);
        Assert.Equal(1, t.NetMissing);                             // 4 hâlâ kayıp
        Assert.Equal(1, t.OutOfOrder);
        Assert.Equal(2, t.Duplicates);

        Assert.Equal(SequenceResult.Gap, t.Observe(200, out _));
        Assert.Equal(SequenceResult.TooOld, t.Observe(100, out _)); // 64'lük pencere dışında
    }

    [Fact]
    public void Tracker_HandlesWindowShiftLargerThan64()
    {
        var t = new SequenceTracker();
        t.Observe(1, out _);
        t.Observe(1000, out var gap);
        Assert.Equal(998, gap);
        Assert.Equal(SequenceResult.Late, t.Observe(999, out _));
        Assert.Equal(SequenceResult.Duplicate, t.Observe(1000, out _));
    }

    [Fact]
    public void Tracker_RandomPermutationWithinWindow_CountsEveryPacketExactlyOnce()
    {
        var rng = new Random(7);
        var seqs = Enumerable.Range(1, 5000).Select(i => (long)i).ToArray();
        // Yerel karıştırma: 32'lik bloklar kendi içinde karıştırılır (kayma < 64'lük pencere).
        for (var b = 0; b < seqs.Length; b += 32)
            rng.Shuffle(seqs.AsSpan(b, Math.Min(32, seqs.Length - b)));
        var t = new SequenceTracker();
        foreach (var s in seqs) t.Observe(s, out _);
        Assert.Equal(0, t.NetMissing);
        Assert.Equal(0, t.Duplicates);
        Assert.Equal(5000, t.Highest);
    }

    [Fact]
    public void LatencyReservoir_ComputesAverageAndPercentiles()
    {
        var r = new LatencyReservoir();
        for (var i = 1; i <= 1000; i++) r.Record(i);
        var s = r.Collect();
        Assert.Equal(1000, s.Count);
        Assert.Equal(500.5, s.Average, 1);
        Assert.InRange(s.P50, 499, 501);
        Assert.InRange(s.P95, 949, 951);
        Assert.InRange(s.P99, 989, 991);
        Assert.Equal(1000, s.Max);

        // Sonraki toplama yalnızca yeni örnekleri içerir.
        r.Record(5);
        var s2 = r.Collect();
        Assert.Equal(1, s2.Count);
        Assert.Equal(5, s2.Max);
        Assert.Equal(0, r.Collect().Count);
    }

    [Fact]
    public async Task PipelineMetrics_AreAccurateUnderConcurrentIncrements()
    {
        var m = new PipelineMetrics();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 100_000; i++)
            {
                m.Produced();
                m.EndToEnd.Record(1);
            }
        })));
        Assert.Equal(800_000, m.Read().Produced);
        Assert.Equal(800_000, m.EndToEnd.Collect().Count);
    }
}
