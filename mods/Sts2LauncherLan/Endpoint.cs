using System;
using System.Linq;

namespace Sts2LauncherLan;

/// <summary>Parses "host", "host:port" (also with a full-width colon) and a separate port box.</summary>
public static class Endpoint
{
    public static bool TryParse(string hostText, string portText, ushort defaultPort, out string host, out ushort port, out string error)
    {
        host = (hostText ?? "").Trim();
        string portPart = (portText ?? "").Trim();
        port = 0;
        error = "";
        int colon = Math.Max(host.LastIndexOf(':'), host.LastIndexOf('：'));
        if (colon > 0 && host.IndexOf(':') == host.LastIndexOf(':'))
        {
            string inline = host[(colon + 1)..].Trim();
            host = host[..colon].Trim();
            if (inline.Length > 0) portPart = inline;
        }
        if (host.Length == 0)
        {
            error = "请输入房主的 IP 地址。";
            return false;
        }
        if (host.Any(char.IsWhiteSpace) || host.Length > 253)
        {
            error = "IP 地址格式不对。";
            return false;
        }
        if (portPart.Length == 0)
        {
            port = defaultPort;
            return true;
        }
        if (!ushort.TryParse(portPart, out port) || port == 0)
        {
            error = "端口必须是 1 到 65535 之间的数字。";
            return false;
        }
        return true;
    }
}
