using System.Buffers.Binary;
using PCHealth.Core.History;
using PCHealth.Core.Smart;
using Xunit;

namespace PCHealth.Tests;

public class LifeEstimateTests
{
    [Fact]
    public void Ssd_UsesWearAndHoursSinceNew()
    {
        // 10 % gastado en 4.000 h → le quedan 36.000 h; a 8 h/día son ~12,3 años.
        var e = LifeEstimate.For(isSsd: true, healthPercent: 90, powerOnHours: 4000)!;
        Assert.InRange(e.Years!.Value, 12, 12.5);
        Assert.Equal("A tu ritmo, le quedan unos 12 años", e.Text);
        Assert.Contains("8 horas de uso al día", e.Detail);
    }

    [Fact]
    public void Ssd_MeasuredHoursPerDayChangeTheResult()
    {
        var e = LifeEstimate.For(true, 90, 4000, hoursPerDay: 16)!;
        Assert.InRange(e.Years!.Value, 6, 6.5);
        Assert.Contains("unas 16 horas al día", e.Detail);
    }

    [Fact]
    public void Ssd_MeasuredWearRateWins()
    {
        // 0,01 puntos al día → 50 puntos que quedan duran 5.000 días (~13,7 años).
        var e = LifeEstimate.For(true, 50, 20000, hoursPerDay: 8, usedPerDay: 0.01)!;
        Assert.InRange(e.Years!.Value, 13.5, 14);
        Assert.Contains("al mes", e.Detail);
    }

    [Fact]
    public void Ssd_AlmostNew_AndCappedAndWornOut()
    {
        Assert.StartsWith("Casi sin desgaste", LifeEstimate.For(true, 100, 300)!.Text);
        Assert.StartsWith("Casi sin desgaste", LifeEstimate.For(true, 98, 100)!.Text);
        Assert.Equal("A tu ritmo, le quedan más de 20 años", LifeEstimate.For(true, 97, 5000)!.Text);
        Assert.Equal("Ha llegado al final de su vida útil", LifeEstimate.For(true, 0, 9000)!.Text);
        Assert.Equal("A tu ritmo, le quedan unos 3 meses", LifeEstimate.For(true, 1, 1000, usedPerDay: 1 / 90.0)!.Text);
        Assert.Null(LifeEstimate.For(true, null, 1000));
    }

    [Fact]
    public void Hdd_TalksAboutAgeInstead()
    {
        Assert.Null(LifeEstimate.For(false, null, null));
        Assert.Equal("Lleva 500 horas encendido", LifeEstimate.For(false, null, 500)!.Text);
        var old = LifeEstimate.For(false, null, 24 * 365 * 6)!;
        Assert.Equal("Lleva 6 años encendido: es un disco veterano", old.Text);
        Assert.Contains("copia de seguridad", old.Detail);
    }

    [Fact]
    public void Rates_NeedTwoWeeksOfHistory()
    {
        static HistorySnapshot Day(int d, double hours, double used) => new(
            new DateOnly(2026, 11, 1).AddDays(d), new DateTime(2026, 11, 1).AddDays(d), 90, null, [],
            [new SmartSample("S1", "SSD", SmartMetrics.PowerOnHours, hours), new SmartSample("S1", "SSD", SmartMetrics.NvmeUsed, used),
             new SmartSample("OTRO", "HDD", SmartMetrics.PowerOnHours, 99999 + d * 24)], []);

        var shortSpan = new[] { Day(0, 1000, 5), Day(10, 1060, 5) };
        Assert.Equal((null, null), LifeEstimate.Rates(shortSpan, "S1"));

        var history = new[] { Day(0, 1000, 5), Day(15, 1090, 5), Day(30, 1180, 6) };
        var (hours, used) = LifeEstimate.Rates(history, "S1");
        Assert.Equal(6, hours!.Value, 3);
        Assert.InRange(used!.Value, 0.03, 0.04);
    }
}

public class SatPassThroughTests
{
    [Fact]
    public void BuildsAtaPassThrough12ForSmartRead()
    {
        var buf = AtaSmartReader.BuildSatRequest(0xD0);
        Assert.Equal(AtaSmartReader.ScsiDataOffset + 512, buf.Length);
        Assert.Equal(56, BinaryPrimitives.ReadUInt16LittleEndian(buf));
        Assert.Equal(12, buf[6]);
        Assert.Equal(32, buf[7]);
        Assert.Equal(1, buf[8]);
        Assert.Equal(512u, BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(12)));
        Assert.Equal(88ul, BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(24)));
        Assert.Equal(56u, BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(32)));
        Assert.Equal(new byte[] { 0xA1, 0x08, 0x0E, 0xD0, 1, 1, 0x4F, 0xC2, 0xA0, 0xB0, 0, 0 }, buf[36..48]);
    }
}
