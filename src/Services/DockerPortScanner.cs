using System.Diagnostics;
using System.Text.RegularExpressions;

namespace PortMonitor.Services;

/// <summary>
/// 通过 docker ps 解析容器端口映射。
/// </summary>
public sealed partial class DockerPortScanner
{
    [GeneratedRegex(@"((?:[\d\.]+|(?:\[::\])):(\d+))->(\d+)/(tcp|udp)", RegexOptions.IgnoreCase)]
    private static partial Regex PortMappingRegex();

    public IReadOnlyList<PortMonitor.Models.PortOccupancyInfo> Scan()
    {
        if (!IsDockerAvailable())
        {
            return [];
        }

        try
        {
            var output = RunDockerPs();
            return ParseDockerOutput(output);
        }
        catch
        {
            return [];
        }
    }

    private static bool IsDockerAvailable()
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "docker",
                Arguments = "version --format {{.Server.Version}}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            process.WaitForExit(5000);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string RunDockerPs()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "docker",
            Arguments = "ps --format \"{{.Names}}\t{{.Ports}}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动 docker 命令");

        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(10000);

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(process.StandardError.ReadToEnd());
        }

        return output;
    }

    private static List<PortMonitor.Models.PortOccupancyInfo> ParseDockerOutput(string output)
    {
        var results = new List<PortMonitor.Models.PortOccupancyInfo>();

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var tabIndex = line.IndexOf('\t');
            if (tabIndex <= 0)
            {
                continue;
            }

            var containerName = line[..tabIndex].Trim();
            var portsPart = line[(tabIndex + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(portsPart) || portsPart == "<none>")
            {
                continue;
            }

            foreach (Match match in PortMappingRegex().Matches(portsPart))
            {
                var hostBinding = match.Groups[1].Value;
                var hostPort = int.Parse(match.Groups[2].Value);
                var containerPort = int.Parse(match.Groups[3].Value);
                var protocol = match.Groups[4].Value.ToUpperInvariant();
                var hostAddress = hostBinding.Contains(':')
                    ? hostBinding[..hostBinding.LastIndexOf(':')]
                    : hostBinding;

                if (hostAddress is "[::]" or "::")
                {
                    hostAddress = "::";
                }

                results.Add(new PortMonitor.Models.PortOccupancyInfo
                {
                    Protocol = protocol,
                    LocalAddress = hostAddress,
                    LocalPort = hostPort,
                    RemoteAddress = containerName,
                    RemotePort = containerPort,
                    State = "Docker 映射",
                    ProcessId = 0,
                    ProcessName = $"docker ({containerName})",
                    ProcessPath = $"容器: {containerName} → {containerPort}/{protocol.ToLowerInvariant()}",
                    SourceKind = PortMonitor.Models.PortSourceKind.DockerPublished,
                    ContainerName = containerName
                });
            }
        }

        return results;
    }
}
