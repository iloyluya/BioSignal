using BioSignal.Api.Domain;
using BioSignal.Api.Signal;
using BioSignal.Api.Simulation;

namespace BioSignal.Tests;

public class SignalTests
{
    private static (EcgSynthesizer Synth, RPeakDetector Detector) Run(double hr, bool irregular, int seconds, int seed = 1)
    {
        var synth = new EcgSynthesizer(250, seed);
        var detector = new RPeakDetector(250);
        var buffer = new float[10];
        for (var i = 0; i < seconds * 25; i++)
        {
            var first = synth.SampleIndex;
            synth.Generate(buffer, hr, irregular);
            detector.Process(first, buffer);
        }
        return (synth, detector);
    }

    [Theory]
    [InlineData(45)]
    [InlineData(74)]
    [InlineData(132)]
    [InlineData(165)]
    public void RPeakDetector_RecoversSyntheticHeartRate(double hr)
    {
        var (_, detector) = Run(hr, irregular: false, seconds: 30);
        Assert.NotNull(detector.HeartRate);
        Assert.InRange(detector.HeartRate!.Value, hr - 4, hr + 4);
    }

    [Fact]
    public void Detector_PeakCountMatchesGeneratedBeats()
    {
        var (synth, detector) = Run(80, irregular: false, seconds: 60);
        // Sentezleyicinin ürettiği atım sayısı ile tespit edilen R tepeleri en fazla 1 farklı olabilir.
        Assert.InRange(detector.PeakCount, synth.BeatCount - 1, synth.BeatCount + 1);
    }

    [Fact]
    public void IrregularRhythm_HasMuchHigherRrVariability()
    {
        static double Cv(RrInterval[] rr)
        {
            var ms = rr.Select(r => r.Milliseconds).ToArray();
            var mean = ms.Average();
            return Math.Sqrt(ms.Select(x => (x - mean) * (x - mean)).Average()) / mean;
        }

        var regular = Run(90, irregular: false, seconds: 60).Detector.RecentIntervals();
        var irregular = Run(90, irregular: true, seconds: 60).Detector.RecentIntervals();
        Assert.True(regular.Length > 40 && irregular.Length > 40);
        Assert.True(Cv(irregular) > 3 * Cv(regular), $"düzenli CV={Cv(regular):F3}, düzensiz CV={Cv(irregular):F3}");
    }

    [Fact]
    public void EcgAmplitude_IsPhysiologicallyPlausible()
    {
        var synth = new EcgSynthesizer(250, 3);
        var buf = new float[250 * 10];
        synth.Generate(buf, 75, false);
        Assert.InRange(buf.Max(), 0.8f, 1.8f);   // R tepesi
        Assert.InRange(buf.Min(), -0.6f, -0.1f); // S çukuru
    }

    [Fact]
    public void Detector_ResetsOnLargeGap_InsteadOfProducingBogusRr()
    {
        var synth = new EcgSynthesizer(250, 5);
        var detector = new RPeakDetector(250);
        var buf = new float[250 * 5];
        synth.Generate(buf, 70, false);
        detector.Process(0, buf);
        Assert.NotNull(detector.HeartRate);

        // 3 saniyelik boşluk (kayıp paketler) sonrası veri: dedektör sıfırlanmalı.
        synth.Skip(750, 70);
        var after = new float[100];
        synth.Generate(after, 70, false);
        detector.Process(250 * 5 + 750, after);
        Assert.Null(detector.HeartRate);
    }

    [Fact]
    public void Synthesizer_IsDeterministicForSameSeed()
    {
        var a = new float[500];
        var b = new float[500];
        new EcgSynthesizer(250, 42).Generate(a, 70, false);
        new EcgSynthesizer(250, 42).Generate(b, 70, false);
        Assert.Equal(a, b);
    }

    [Theory]
    [InlineData(PatientScenario.Normal)]
    [InlineData(PatientScenario.Tachycardia)]
    [InlineData(PatientScenario.Bradycardia)]
    [InlineData(PatientScenario.Hypoxemia)]
    [InlineData(PatientScenario.Fever)]
    public void PhysiologyModel_StaysAroundScenarioTargets(PatientScenario scenario)
    {
        var t0 = 1_700_000_000_000.0;
        var model = new PhysiologyModel(scenario, 11, t0);
        var target = ScenarioCatalog.Targets(scenario);
        var hr = new List<double>();
        var spo2 = new List<double>();
        for (var s = 1; s <= 600; s++)
        {
            var v = model.Sample(t0 + s * 1000);
            hr.Add(v.HeartRate);
            spo2.Add(v.SpO2);
        }
        Assert.InRange(hr.Average(), target.HeartRate - 10, target.HeartRate + 10);
        Assert.InRange(spo2.Average(), target.SpO2 - 2.5, target.SpO2 + 2.5);
        Assert.All(spo2, x => Assert.InRange(x, 60, 100));
    }

    [Fact]
    public void PhysiologyModel_MovesTowardNewScenarioAfterSwitch()
    {
        var t0 = 1_700_000_000_000.0;
        var model = new PhysiologyModel(PatientScenario.Normal, 3, t0);
        model.SetScenario(PatientScenario.Tachycardia);
        var v = model.Sample(t0 + 60_000);
        Assert.True(v.HeartRate > 115, $"60 sn sonra nabız {v.HeartRate:F0}");
    }

    [Fact]
    public void PhysiologyModel_IsStableWithLargeTimeSteps()
    {
        // Kesin OU ayrıklaştırması: 10 sn adımda bile salınım/ıraksama olmamalı.
        var t0 = 0.0;
        var model = new PhysiologyModel(PatientScenario.Normal, 9, t0);
        for (var s = 1; s <= 2000; s++)
        {
            var v = model.Sample(t0 + s * 10_000);
            Assert.InRange(v.HeartRate, 40, 110);
        }
    }
}
