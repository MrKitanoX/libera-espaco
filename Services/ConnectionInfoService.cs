using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

public sealed record ConnectionInfo(ConnectionKind Kind, string Name, string Adapter, double? LinkMbps);

/// <summary>Adaptador de rede em uso, lido só do Windows (não envia nada para a rede).</summary>
public static class ConnectionInfoService
{
    /// <summary>Null quando não há rota para a internet.</summary>
    public static ConnectionInfo? GetCurrent()
    {
        try
        {
            if (ActiveInterface() is not { } nic) return null;
            var row = ReadRow(nic, nic.GetIPProperties());
            var mbps = row?.ReceiveBps is > 0 and var bps ? bps / 1e6 : nic.Speed > 0 ? nic.Speed / 1e6 : (double?)null;
            var kind = Classify(nic.NetworkInterfaceType, row?.Hardware ?? true);
            // a velocidade de um adaptador virtual (VPN) é inventada pelo driver
            return new ConnectionInfo(kind, nic.Name, nic.Description, kind == ConnectionKind.Virtual ? null : mbps);
        }
        catch (Exception ex) { Log.Error("Falha ao ler o adaptador de rede", ex); }
        return null;
    }

    /// <summary>Adaptador por onde passa a rota para a internet.</summary>
    internal static NetworkInterface? ActiveInterface()
    {
        var local = LocalAddress(AddressFamily.InterNetwork, "1.1.1.1") ?? LocalAddress(AddressFamily.InterNetworkV6, "2606:4700:4700::1111");
        return local is null ? null : NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(local)));
    }

    internal static bool HasIPv6Route() => LocalAddress(AddressFamily.InterNetworkV6, "2606:4700:4700::1111") is not null;

    public static ConnectionKind Classify(NetworkInterfaceType type, bool hardware)
    {
        if (type is NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2) return ConnectionKind.Mobile;
        if (!hardware || type is NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp or NetworkInterfaceType.Loopback) return ConnectionKind.Virtual;
        return type switch
        {
            NetworkInterfaceType.Wireless80211 => ConnectionKind.WiFi,
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => ConnectionKind.Cable,
            _ => ConnectionKind.Unknown
        };
    }

    /// <summary>"Conectar" um socket UDP só consulta a tabela de rotas: nenhum pacote sai do PC.</summary>
    private static IPAddress? LocalAddress(AddressFamily family, string target)
    {
        try
        {
            using var s = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(IPAddress.Parse(target), 443);
            return (s.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException) { return null; }
    }

    private static (bool Hardware, long ReceiveBps)? ReadRow(NetworkInterface nic, IPInterfaceProperties props)
    {
        try
        {
            var index = nic.Supports(NetworkInterfaceComponent.IPv4) ? props.GetIPv4Properties().Index : props.GetIPv6Properties().Index;
            // MIB_IF_ROW2: 1352 bytes; só interessam o índice, os sinalizadores e a velocidade de recepção
            var row = new byte[1352];
            BitConverter.TryWriteBytes(row.AsSpan(8), index);
            if (GetIfEntry2(row) != 0) return null;
            var bps = BitConverter.ToInt64(row, 1200);
            return ((row[1152] & 1) != 0, bps);
        }
        catch (Exception ex) { Log.Warn("GetIfEntry2: " + ex.Message); return null; }
    }

    [DllImport("iphlpapi.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetIfEntry2([In, Out] byte[] row);
}
