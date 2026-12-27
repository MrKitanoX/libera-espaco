using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

/// <summary>Serviço de DNS público. Sem endereços: automático, o que o roteador informar.</summary>
public sealed record DnsProvider(string Id, string Name, string Description, IReadOnlyList<string> V4, IReadOnlyList<string> V6);

/// <summary>DNS configurado num adaptador. Manual vazio = automático.</summary>
public sealed record DnsState(string AdapterId, string AdapterName, int? Index4, int? Index6, bool Dhcp4, bool HasV6Route,
    IReadOnlyList<string> Manual4, IReadOnlyList<string> Manual6, IReadOnlyList<string> Automatic, IReadOnlyList<string> InUse)
{
    public bool IsAutomatic => Manual4.Count == 0 && Manual6.Count == 0;
}

/// <summary>Configuração anterior à última troca, para desfazer.</summary>
public sealed class DnsBackup
{
    public string AdapterId { get; set; } = "";
    public List<string> V4 { get; set; } = [];
    public List<string> V6 { get; set; } = [];
}

/// <summary>
/// Lê, compara e troca o servidor DNS do adaptador em uso. Antes de trocar confere se o servidor responde nesta rede;
/// depois, se os sites continuam abrindo. Se não, volta ao que estava.
/// </summary>
public static class DnsService
{
    public const string AutomaticId = "auto", CustomId = "custom";

    public static IReadOnlyList<DnsProvider> Providers() =>
    [
        new(AutomaticId, L.T("Automático"), L.T("O que o provedor informar."), [], []),
        new("cloudflare", "Cloudflare", L.T("Rápido, sem filtros."), ["1.1.1.1", "1.0.0.1"], ["2606:4700:4700::1111", "2606:4700:4700::1001"]),
        new("google", "Google", L.T("Muito usado, sem filtros."), ["8.8.8.8", "8.8.4.4"], ["2001:4860:4860::8888", "2001:4860:4860::8844"]),
        new("quad9", "Quad9", L.T("Bloqueia sites perigosos."), ["9.9.9.9", "149.112.112.112"], ["2620:fe::fe", "2620:fe::9"]),
        new("opendns", "OpenDNS", L.T("Bloqueia golpes conhecidos."), ["208.67.222.222", "208.67.220.220"], ["2620:119:35::35", "2620:119:53::53"]),
        new("adguard", "AdGuard", L.T("Bloqueia anúncios e rastreadores."), ["94.140.14.14", "94.140.15.15"], ["2a10:50c0::ad1:ff", "2a10:50c0::ad2:ff"]),
        new("cloudflare-security", L.T("Cloudflare Segurança"), L.T("Bloqueia vírus e golpes."), ["1.1.1.2", "1.0.0.2"], ["2606:4700:4700::1112", "2606:4700:4700::1002"]),
        new("cloudflare-family", L.T("Cloudflare Família"), L.T("Bloqueia vírus e conteúdo adulto."), ["1.1.1.3", "1.0.0.3"], ["2606:4700:4700::1113", "2606:4700:4700::1003"]),
    ];

    /// <summary>Serviço que corresponde aos endereços configurados, ou null se forem outros.</summary>
    public static DnsProvider? Identify(IReadOnlyList<DnsProvider> providers, DnsState s)
        => s.IsAutomatic ? providers.First(p => p.Id == AutomaticId)
            : providers.FirstOrDefault(p => p.V4.Count > 0 && s.Manual4.Count > 0 && s.Manual4.All(p.V4.Contains) && s.Manual6.All(p.V6.Contains));

    /// <summary>Endereço em forma canônica, ou null se não for um IP completo que possa ser um servidor.</summary>
    public static string? Normalize(string text)
    {
        text = text.Trim();
        if (text.Contains('%') || !IPAddress.TryParse(text, out var ip)) return null;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return text.Split('.').Length == 4 && b[0] is > 0 and < 224 ? ip.ToString() : null; // "1.1" também passa no TryParse
        }
        return ip.IsIPv6Multicast || ip.Equals(IPAddress.IPv6Any) || ip.IsIPv4MappedToIPv6 ? null : ip.ToString();
    }

    // ------------------------------------------------------------------------------------------------ leitura

    /// <summary>Null sem conexão com a internet.</summary>
    public static DnsState? Read()
    {
        try { return ConnectionInfoService.ActiveInterface() is { } nic ? ReadInterface(nic) : null; }
        catch (Exception ex) { Log.Error("Falha ao ler o DNS", ex); return null; }
    }

    private static DnsState? ReadById(string id)
        => NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } nic ? ReadInterface(nic) : null;

    private static DnsState ReadInterface(NetworkInterface nic)
    {
        var props = nic.GetIPProperties();
        int? v4 = null, v6 = null;
        var dhcp = false;
        if (nic.Supports(NetworkInterfaceComponent.IPv4) && props.GetIPv4Properties() is { } p4) { v4 = p4.Index; dhcp = p4.IsDhcpEnabled; }
        if (nic.Supports(NetworkInterfaceComponent.IPv6) && props.GetIPv6Properties() is { } p6) v6 = p6.Index;
        var manual4 = Servers("Tcpip", nic.Id, "NameServer");
        var manual6 = Servers("Tcpip6", nic.Id, "NameServer");
        // os fec0:0:0:ffff::1..3 são endereços antigos que o Windows lista quando não há DNS em IPv6
        var inUse = props.DnsAddresses.Where(a => !a.IsIPv6SiteLocal).Select(a => a.ToString()).Distinct().ToList();
        return new DnsState(nic.Id, nic.Name, v4, v6, dhcp, ConnectionInfoService.HasIPv6Route(), manual4, manual6, Servers("Tcpip", nic.Id, "DhcpNameServer"), inUse);
    }

    private static List<string> Servers(string stack, string adapterId, string value)
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + stack + @"\Parameters\Interfaces\" + adapterId);
        return ParseServers(k?.GetValue(value) as string);
    }

    internal static List<string> ParseServers(string? text)
        => (text ?? "").Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries).Select(s => IPAddress.TryParse(s, out var ip) ? ip.ToString() : "").Where(s => s.Length > 0).ToList();

    // ------------------------------------------------------------------------------------------------ comparação

    /// <summary>Tempo mediano de resposta em ms, ou null se o servidor não responder nesta rede.</summary>
    public static async Task<double?> MeasureAsync(string server, int rounds, CancellationToken ct)
    {
        var times = new List<double>();
        var misses = 0;
        for (var i = 0; i < rounds && misses < 3; i++)
        {
            if (await QueryAsync(server, "www.google.com", TimeSpan.FromSeconds(1.5), ct) is { } ms) times.Add(ms); else misses++;
        }
        if (times.Count == 0) return null;
        times.Sort();
        return times[times.Count / 2];
    }

    private static async Task<double?> QueryAsync(string server, string host, TimeSpan timeout, CancellationToken ct)
    {
        var address = IPAddress.Parse(server);
        var id = (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue + 1);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            using var s = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            await s.ConnectAsync(new IPEndPoint(address, 53), limit.Token);
            var sw = Stopwatch.StartNew();
            await s.SendAsync(BuildQuery(id, host), SocketFlags.None, limit.Token);
            var buffer = new byte[1500];
            while (true)
            {
                var n = await s.ReceiveAsync(buffer, SocketFlags.None, limit.Token);
                if (IsAnswer(buffer.AsSpan(0, n), id)) return sw.Elapsed.TotalMilliseconds;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (SocketException) { return null; }
    }

    internal static byte[] BuildQuery(ushort id, string host)
    {
        var q = new List<byte> { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 }; // pergunta comum, com recursão
        foreach (var label in host.Split('.')) { q.Add((byte)label.Length); q.AddRange(Encoding.ASCII.GetBytes(label)); }
        q.AddRange([0, 0, 1, 0, 1]); // registro A, internet
        return [.. q];
    }

    /// <summary>Resposta à nossa pergunta, sem erro e com pelo menos um endereço.</summary>
    internal static bool IsAnswer(ReadOnlySpan<byte> b, ushort id)
        => b.Length >= 12 && BinaryPrimitives.ReadUInt16BigEndian(b) == id && (b[2] & 0x80) != 0 && (b[3] & 0x0F) == 0 && BinaryPrimitives.ReadUInt16BigEndian(b[6..]) > 0;

    // ------------------------------------------------------------------------------------------------ troca

    /// <summary>Comandos do netsh, pelo índice do adaptador. Lista vazia = automático.</summary>
    internal static IReadOnlyList<string> Commands(string stack, int index, IReadOnlyList<string> servers)
    {
        if (servers.Count == 0) return ["interface " + stack + " set dnsservers name=" + index + " source=dhcp"];
        var list = new List<string> { "interface " + stack + " set dnsservers name=" + index + " source=static address=" + servers[0] + " validate=no" };
        for (var i = 1; i < servers.Count; i++) list.Add("interface " + stack + " add dnsservers name=" + index + " address=" + servers[i] + " index=" + (i + 1) + " validate=no");
        return list;
    }

    /// <summary>Troca o DNS do adaptador. Devolve o erro para mostrar, ou null se deu certo. O estado anterior fica guardado para desfazer.</summary>
    public static async Task<string?> ApplyAsync(DnsState before, IReadOnlyList<string> v4, IReadOnlyList<string> v6, CancellationToken ct)
    {
        if (v4.Count == 0 && v6.Count == 0 && !before.Dhcp4)
            return L.T("Esta conexão usa IP fixo, então não existe DNS automático. Escolha um servidor da lista.");
        // sem rota IPv6 esses servidores só atrasariam cada consulta
        if (!before.HasV6Route || before.Index6 is null) v6 = [];
        if (v4.Count > 0 && before.Index4 is null || v4.Count == 0 && v6.Count == 0 && before.Index4 is null && before.Index6 is null)
            return L.T("Este adaptador não aceita a troca de DNS.");

        var check = v4.Concat(v6).ToList();
        if (check.Count > 0)
        {
            var answers = await Task.WhenAll(check.Select(s => MeasureAsync(s, 3, ct)));
            if (answers.All(a => a is null)) return L.T("O servidor não respondeu nesta rede. Nada foi mudado.");
        }
        ct.ThrowIfCancellationRequested();

        // daqui em diante vai até o fim, para não deixar a configuração pela metade
        var error = await Task.Run(() => Set(before, v4, v6), CancellationToken.None);
        if (error is null && !await ResolvesAsync()) error = L.T("Os sites pararam de abrir com esse servidor.");
        if (error is null)
        {
            SettingsService.Current.DnsBackup = new DnsBackup { AdapterId = before.AdapterId, V4 = [.. before.Manual4], V6 = [.. before.Manual6] };
            SettingsService.Save();
            Log.Info("DNS de " + before.AdapterName + ": " + Describe(before.Manual4, before.Manual6) + " -> " + Describe(v4, v6));
            return null;
        }
        Log.Warn("Troca de DNS desfeita: " + error);
        var undo = await Task.Run(() => Set(ReadById(before.AdapterId) ?? before, before.Manual4, before.Manual6), CancellationToken.None);
        return error + " " + (undo is null ? L.T("A configuração anterior foi restaurada.") : L.T("Não foi possível restaurar a configuração anterior: ") + undo);
    }

    private static string Describe(IReadOnlyList<string> v4, IReadOnlyList<string> v6) => v4.Count + v6.Count == 0 ? "automático" : string.Join(", ", v4.Concat(v6));

    private static string? Set(DnsState now, IReadOnlyList<string> v4, IReadOnlyList<string> v6)
    {
        var commands = new List<string>();
        if (now.Index4 is { } i4 && !now.Manual4.SequenceEqual(v4)) commands.AddRange(Commands("ipv4", i4, v4));
        if (now.Index6 is { } i6 && !now.Manual6.SequenceEqual(v6)) commands.AddRange(Commands("ipv6", i6, v6));
        foreach (var c in commands)
        {
            var (code, output) = ProcessUtil.Run("netsh.exe", c, 30000);
            if (code == 0) continue;
            Log.Warn("netsh " + c + " retornou " + code + ": " + output);
            return L.T("O Windows recusou a troca.");
        }
        var after = ReadById(now.AdapterId);
        if (after is null || !after.Manual4.SequenceEqual(v4) || (now.Index6 is not null && !after.Manual6.SequenceEqual(v6)))
            return L.T("O Windows não guardou a nova configuração.");
        ProcessUtil.Run("ipconfig.exe", "/flushdns", 15000);
        return null;
    }

    private static async Task<bool> ResolvesAsync()
    {
        foreach (var host in new[] { "www.google.com", "www.microsoft.com", "www.cloudflare.com" })
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if ((await Dns.GetHostAddressesAsync(host, limit.Token)).Length > 0) return true;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException) { }
        }
        return false;
    }
}
