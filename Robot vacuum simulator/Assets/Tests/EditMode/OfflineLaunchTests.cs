using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;

namespace RobotVacuum.Tests
{
    /// <summary>
    /// The build starts and runs on a fresh PC with no network: nothing is sent to Unity's servers, and no code that
    /// runs on its own at start-up opens a connection. The network features (workers, the cloud) only connect when
    /// the user starts them.
    /// </summary>
    public class OfflineLaunchTests
    {
        static readonly string Project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Project }.Concat(parts).ToArray()));

        // Calls that open a connection or listen for one.
        static readonly Regex NetworkCall = new Regex(
            @"\b(UnityWebRequest|HttpClient|HttpWebRequest|WebRequest\.Create|WebClient|TcpClient|TcpListener|UdpClient|new\s+Socket|Dns\.Get|Ping\s*\()");

        [Test]
        public void NothingIsSentToUnity()
        {
            string player = Read("ProjectSettings", "ProjectSettings.asset");
            StringAssert.Contains("submitAnalytics: 0", player, "hardware statistics");
            StringAssert.Contains("enableCrashReportAPI: 0", player);

            string services = Read("ProjectSettings", "UnityConnectSettings.asset");
            Assert.IsFalse(Regex.IsMatch(services, @"m_Enabled: 1"), "every Unity cloud service (analytics, ads, purchasing, insights) is off");
            StringAssert.Contains("m_EngineDiagnosticsEnabled: 0", services);
            StringAssert.Contains("m_EnableCloudDiagnosticsReporting: 0", services);
        }

        [Test]
        public void NoPackageNeedsUnityServices()
        {
            string manifest = Read("Packages", "manifest.json");
            Assert.IsFalse(Regex.IsMatch(manifest, @"""com\.unity\.(services\.|analytics|purchasing|ads|remote-config|cloud)"),
                "a Unity Gaming Services package would sign in or send data at start-up");
        }

        [Test]
        public void StartUpCode_OpensNoConnections()
        {
            var offenders = Directory.GetFiles(Path.Combine(Application.dataPath, "Scripts"), "*.cs", SearchOption.AllDirectories)
                .Where(path =>
                {
                    string source = File.ReadAllText(path);
                    return source.Contains("RuntimeInitializeOnLoadMethod") && NetworkCall.IsMatch(source);
                })
                .Select(path => path.Substring(Application.dataPath.Length + 1))
                .ToList();
            CollectionAssert.IsEmpty(offenders, "code Unity runs on its own at start-up must not connect to anything");
        }

        [Test]
        public void ConnectionsLiveOnlyInTheNetworkFeatures()
        {
            string scripts = Path.Combine(Application.dataPath, "Scripts");
            string network = Path.Combine(scripts, "Network") + Path.DirectorySeparatorChar;
            var outside = Directory.GetFiles(scripts, "*.cs", SearchOption.AllDirectories)
                .Where(path => !path.StartsWith(network) && NetworkCall.IsMatch(File.ReadAllText(path)))
                .Select(path => path.Substring(scripts.Length + 1))
                .ToList();
            CollectionAssert.IsEmpty(outside, "only the network workers (Scripts/Network) open connections, and only when the user starts them");
        }
    }
}
