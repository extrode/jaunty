using System.ComponentModel;
using System.Diagnostics;

namespace Extrode.Jaunty.Tests.Unit.Write;

public class CsvImportKillOnCancelTests
{
    [Theory]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(Win32Exception))]
    [InlineData(typeof(NotSupportedException))]
    [InlineData(typeof(AggregateException))]
    public void KillIgnoringExit_SwallowsTheExitRaceExceptions(Type thrown)
        => CsvImportExtensions.KillIgnoringExit(() => throw (Exception)Activator.CreateInstance(thrown)!);

    [Fact]
    public void KillIgnoringExit_LetsOtherExceptionsThrough()
        => Assert.Throws<UnauthorizedAccessException>(
            () => CsvImportExtensions.KillIgnoringExit(() => throw new UnauthorizedAccessException()));

#if NET
    [Fact]
    public void KillProcessTree_EndsAChildHoldingTheParentsStdout()
    {
        ProcessStartInfo psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c \"echo started& ping -n 60 127.0.0.1\"")
            : new ProcessStartInfo("/bin/sh", "-c \"echo started; sleep 60; echo done\"");
        psi.RedirectStandardOutput = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;

        using Process process = Process.Start(psi)!;
        Assert.Equal("started", process.StandardOutput.ReadLine());
        Thread.Sleep(300);
        Task<string> rest = process.StandardOutput.ReadToEndAsync();

        CsvImportExtensions.KillProcessTree(process);

        Assert.True(rest.Wait(TimeSpan.FromSeconds(15)), "stdout stayed open after the tree was killed");
    }
#endif
}
