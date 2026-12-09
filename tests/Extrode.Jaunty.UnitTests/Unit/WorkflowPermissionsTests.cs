using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using Xunit;

namespace Extrode.Jaunty.Tests.Unit;

public class WorkflowPermissionsTests
{
    [Fact]
    public void EveryWorkflowDeclaresTopLevelPermissions()
    {
        string dir = Path.Combine(LocateRepositoryRoot().FullName, ".github", "workflows");
        string[] workflows = Directory.GetFiles(dir, "*.yml");
        Assert.NotEmpty(workflows);

        string[] missing = workflows
            .Where(path => !Regex.IsMatch(File.ReadAllText(path).Replace("\r\n", "\n"), @"(?m)^permissions:"))
            .Select(Path.GetFileName)
            .ToArray()!;

        Assert.Empty(missing);
    }

    private static DirectoryInfo LocateRepositoryRoot()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Jaunty.slnx")))
                return dir;

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate Jaunty.slnx walking up from '" + AppContext.BaseDirectory + "'.");
    }
}
