namespace Fabrik
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;

    internal sealed class LogStats
    {
        private const string StateEvent = "state";
        private const string HeartbeatEvent = "heartbeat";
        private const string TransferEvent = "transfer";

        public string Role { get; private set; } = "";
        public string Phase { get; private set; } = "";
        public int Download { get; private set; }
        public int Game { get; private set; }
        public int Other { get; private set; }
        public List<string> Transfers { get; } = new List<string>();

        private static readonly Regex StateRe = new Regex(
            @"^(?:\d+(?:\.\d+)?)\s+(?:(?:Info|Warning|Error)\s+)?\b(?<role>Client|Server)MultiplayerManager\.cpp:[0-9]+:\s*[Uu]pdateTick\s*\(\d+\)\s+changing state\s+from\s*\([^)]*\)\s*to\s*\((?<phase>[^)]*)\)",
            RegexOptions.None);

        private static readonly Regex HeartbeatRe = new Regex(
            @"^(?:\d+(?:\.\d+)?)\s+(?:(?:Info|Warning|Error)\s+)?\bUnparsedNetworkMessage\.cpp:[0-9]+:\s*Invalid packet\s*\(type (?:ServerToClientHeartbeat|ClientToServerHeartbeat)\b.*?\bheartbeat sequence number \(\d+\) outside latency window \[\s*\d+\s*,\s*\d+\s*\)",
            RegexOptions.None);

        private static readonly Regex TransferRe = new Regex(
            @"^(?:\d+(?:\.\d+)?)\s+(?:(?:Info|Warning|Error)\s+)?\bFinished\s+download\s*\((?<fields>[^)]*)\)",
            RegexOptions.None);

        private static readonly Regex TransferFieldRe = new Regex(
            @"^\s*(?<number>(?:\d+(?:\.\d+)?|\.\d+))\s*(?<unit>ms|s|MB/s|GB/s|kB/s|B/s|MB|GB|kB|B)\s*$",
            RegexOptions.IgnoreCase);

        public string Feed(string line)
        {
            if (line == null) return null;
            line = line.TrimStart();

            Match m = StateRe.Match(line);
            if (m.Success)
            {
                Role = string.Equals(m.Groups["role"].Value, "Server", StringComparison.OrdinalIgnoreCase)
                    ? "Server"
                    : "Client";
                Phase = m.Groups["phase"].Value.Trim();
                return StateEvent;
            }

            m = HeartbeatRe.Match(line);
            if (m.Success)
            {
                if (Phase.Equals("ConnectedDownloadingMap", StringComparison.OrdinalIgnoreCase))
                    Download++;
                else if (Phase.Equals("InGame", StringComparison.OrdinalIgnoreCase))
                    Game++;
                else
                    Other++;

                return HeartbeatEvent;
            }

            m = TransferRe.Match(line);
            if (m.Success)
            {
                string value;
                if (TrySanitizeTransfer(m.Groups["fields"].Value, out value))
                {
                    Transfers.Add(value);
                    return TransferEvent;
                }
            }

            return null;
        }

        private static bool TrySanitizeTransfer(string fields, out string value)
        {
            value = null;
            string[] parts = fields.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return false;

            List<string> accepted = new List<string>(parts.Length);
            foreach (string part in parts)
            {
                Match fm = TransferFieldRe.Match(part);
                if (fm.Success)
                    accepted.Add(NormalizeUnit(fm.Groups["number"].Value, fm.Groups["unit"].Value));
            }

            if (accepted.Count == 0) return false;

            value = string.Join(", ", accepted);
            return true;
        }

        private static string NormalizeUnit(string number, string unit)
        {
            switch (unit.ToLowerInvariant())
            {
                case "ms": return number + " ms";
                case "s": return number + " s";
                case "mb": return number + " MB";
                case "gb": return number + " GB";
                case "kb": return number + " kB";
                case "b": return number + " B";
                case "mb/s": return number + " MB/s";
                case "gb/s": return number + " GB/s";
                case "kb/s": return number + " kB/s";
                case "b/s": return number + " B/s";
                default: return number + " " + unit;
            }
        }
    }
}
