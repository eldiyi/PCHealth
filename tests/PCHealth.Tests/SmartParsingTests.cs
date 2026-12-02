using System.Buffers.Binary;
using PCHealth.Core.Models;
using PCHealth.Core.Smart;

namespace PCHealth.Tests;

public class SmartParsingTests
{
    [Fact]
    public void Nvme_health_log_is_parsed()
    {
        var log = new byte[512];
        log[0] = 0;                                                   // sin avisos críticos
        BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(1), 299); // 26 °C
        log[3] = 100; log[4] = 10; log[5] = 1;
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(48), 1000); // data units escritas
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(112), 660);
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(128), 3269);

        var n = NvmeHealthReader.Parse(log);

        Assert.Equal(26, n.TemperatureCelsius);
        Assert.Equal(1, n.PercentageUsed);
        Assert.Equal(3269UL, n.PowerOnHours);
        Assert.Equal(660UL, n.PowerCycles);
        Assert.Equal(512_000_000UL, n.BytesWritten);

        var health = HealthEvaluator.EvaluateNvme(n);
        Assert.Equal(HealthLevel.Good, health.Level);
        Assert.Equal(99, health.HealthPercent);
    }

    [Fact]
    public void Nvme_critical_warning_is_bad()
    {
        var log = new byte[512];
        log[0] = 0x08; // solo lectura
        log[3] = 100; log[4] = 10;
        var health = HealthEvaluator.EvaluateNvme(NvmeHealthReader.Parse(log));
        Assert.Equal(HealthLevel.Bad, health.Level);
    }

    private static byte[] AtaSector(params (byte Id, byte Current, ulong Raw)[] attrs)
    {
        var s = new byte[512];
        for (var i = 0; i < attrs.Length; i++)
        {
            var o = 2 + i * 12;
            s[o] = attrs[i].Id;
            s[o + 1] = 0x01; // pre-fallo
            s[o + 3] = attrs[i].Current;
            s[o + 4] = attrs[i].Current;
            for (var b = 0; b < 6; b++) s[o + 5 + b] = (byte)(attrs[i].Raw >> (8 * b));
        }
        return s;
    }

    private static byte[] Thresholds(params (byte Id, byte Threshold)[] t)
    {
        var s = new byte[512];
        for (var i = 0; i < t.Length; i++)
        {
            s[2 + i * 12] = t[i].Id;
            s[2 + i * 12 + 1] = t[i].Threshold;
        }
        return s;
    }

    [Fact]
    public void Ata_attributes_are_parsed_with_thresholds()
    {
        var attrs = AtaSmartReader.Parse(
            AtaSector((0x05, 100, 0), (0x09, 81, 16916), (0xC2, 23, 0x0000_000D_0000_0017)),
            Thresholds((0x05, 10), (0x09, 0)));

        Assert.Equal(3, attrs.Count);
        Assert.Equal(16916UL, attrs.Single(a => a.Id == 0x09).Raw);
        Assert.Equal(10, attrs.Single(a => a.Id == 0x05).Threshold);
        Assert.Equal(23, HealthEvaluator.GetAtaTemperature(attrs));
        Assert.Equal(HealthLevel.Good, HealthEvaluator.EvaluateAta(attrs, isSsd: false).Level);
    }

    [Fact]
    public void Reallocated_sectors_give_caution_and_threshold_breach_gives_bad()
    {
        var caution = AtaSmartReader.Parse(AtaSector((0x05, 100, 8)), Thresholds((0x05, 10)));
        Assert.Equal(HealthLevel.Caution, HealthEvaluator.EvaluateAta(caution, false).Level);

        var bad = AtaSmartReader.Parse(AtaSector((0x05, 5, 4000)), Thresholds((0x05, 10)));
        Assert.Equal(HealthLevel.Bad, HealthEvaluator.EvaluateAta(bad, false).Level);
    }
}
