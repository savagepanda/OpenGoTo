using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Simulation;

namespace OpenGoTo.Tests;

public class BatteryTests
{
    private static readonly ObserverLocation Site = new(40, -75);

    [Fact]
    public void Decodes_the_battery_controllers_reply()
    {
        // Charging, level high, 0x00BC614E µV = 12.345678 V.
        var b = MountBattery.FromAux(Convert.FromHexString("010200BC614E"))!;
        Assert.True(b.Charging);
        Assert.Equal(BatteryLevel.High, b.Level);
        Assert.Equal(12.345678, b.Volts, 6);

        var low = MountBattery.FromAux(Convert.FromHexString("000000812E50"))!; // 8.466 V
        Assert.False(low.Charging);
        Assert.Equal(BatteryLevel.Low, low.Level);
        Assert.Equal(8.466, low.Volts, 3);

        Assert.Null(MountBattery.FromAux([1, 2]));
    }

    [Fact]
    public void Encodes_what_it_decodes()
    {
        var b = new MountBattery(9.87, BatteryLevel.Medium, Charging: false);
        Assert.Equal(b, MountBattery.FromAux(b.ToAux()));
    }

    [Theory]
    [InlineData(10.6, 100)]
    [InlineData(10.20, 100)]
    [InlineData(9.90, 70)]
    [InlineData(9.93, 75)]
    [InlineData(9.60, 20)]
    [InlineData(9.30, 15)]
    [InlineData(7.50, 0)]
    [InlineData(7.0, 0)]
    public void Estimates_the_charge_left_from_the_voltage(double volts, int percent)
    {
        Assert.Equal(percent, new MountBattery(volts, BatteryLevel.Unknown, Charging: false).Percent);
    }

    [Fact]
    public void Gives_no_percentage_while_charging_or_for_another_kind_of_pack()
    {
        var charging = new MountBattery(10.8, BatteryLevel.High, Charging: true);
        Assert.Null(charging.Percent);
        Assert.Equal("Charging", charging.Text);
        Assert.Contains("charging", charging.Details);

        var other = new MountBattery(12.6, BatteryLevel.Medium, Charging: false);
        Assert.Null(other.Percent);
        Assert.Equal("Medium", other.Text);

        Assert.Equal("75%", new MountBattery(9.93, BatteryLevel.High, Charging: false).Text);
    }

    [Fact]
    public async Task An_evolution_reports_its_battery_with_the_status()
    {
        await using var sim = new AuxSimulator { Battery = new MountBattery(9.78, BatteryLevel.Medium, Charging: false) };
        sim.Start();
        await using var mount = new AuxMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        await mount.ConnectAsync(CancellationToken.None);

        var status = await mount.GetStatusAsync(CancellationToken.None);
        Assert.NotNull(status.Battery);
        Assert.Equal(9.78, status.Battery.Volts, 3);
        Assert.Equal(BatteryLevel.Medium, status.Battery.Level);
        Assert.Equal(50, status.Battery.Percent);
    }

    [Fact]
    public async Task A_mount_without_a_battery_shows_none_and_connects_promptly()
    {
        await using var sim = new AuxSimulator { Battery = null };
        sim.Start();
        await using var mount = new AuxMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await mount.ConnectAsync(CancellationToken.None);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.5), $"connecting took {watch.Elapsed.TotalSeconds:0.0} s");

        var status = await mount.GetStatusAsync(CancellationToken.None);
        Assert.Null(status.Battery);
    }
}
