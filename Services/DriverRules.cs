using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LiberaEspaco.Services;

/// <summary>Um pacote de driver de terceiros guardado na Driver Store.</summary>
public sealed record DriverPackage
{
    /// <summary>Nome publicado: oemNN.inf.</summary>
    public string PublishedName { get; init; } = "";
    /// <summary>Nome original do INF, dado pelo fabricante.</summary>
    public string OriginalName { get; init; } = "";
    public string Provider { get; init; } = "";
    public string ClassName { get; init; } = "";
    public string ClassGuid { get; init; } = "";
    public string Signer { get; init; } = "";
    public string ExtensionId { get; init; } = "";
    public DateTime? Date { get; init; }
    public Version? Version { get; init; }

    /// <summary>Pasta em C:\Windows\System32\DriverStore\FileRepository; vazia se não foi localizada.</summary>
    public string StoreFolder { get; init; } = "";
    /// <summary>Tamanho da pasta; null se não deu para medir.</summary>
    public long? SizeBytes { get; init; }
    /// <summary>Algum serviço do pacote inicia junto com o carregador do Windows; null se não deu para saber.</summary>
    public bool? BootStart { get; init; }

    public string PackageId => StoreFolder.Length == 0 ? "" : Path.GetFileName(StoreFolder.TrimEnd('\\'));
}

/// <summary>O que está em uso no computador, incluindo dispositivos desconectados.</summary>
public sealed class DriverUsage
{
    /// <summary>INFs instalados em algum dispositivo ou componente de rede.</summary>
    public HashSet<string> InstalledInfs { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>INFs que o Windows considera a melhor opção para algum dispositivo, mesmo sem estar instalados.</summary>
    public HashSet<string> PreferredInfs { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Pastas da FileRepository citadas por serviços e impressoras.</summary>
    public HashSet<string> PackageIds { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>INF → nome de um dispositivo que o usa.</summary>
    public Dictionary<string, string> DeviceNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>O registro foi lido por inteiro. Sem isso nada é oferecido.</summary>
    public bool RegistryChecked { get; set; }
    /// <summary>A lista de dispositivos do pnputil foi lida. Sem isso nada vem marcado.</summary>
    public bool DevicesChecked { get; set; }

    public bool IsInstalled(DriverPackage p) => InstalledInfs.Contains(p.PublishedName) || (p.PackageId.Length > 0 && PackageIds.Contains(p.PackageId));
}

public enum DriverReason
{
    Offered,
    UsageUnknown,
    InvalidName,
    InUse,
    Preferred,
    Microsoft,
    ExtensionOrComponent,
    CriticalClass,
    BootStart,
    IncompleteData,
    NoNewerVersion,
    UncertainOrder
}

public enum DriverDoubt { DevicesNotChecked, ReplacementNotInUse, SensitiveClass, UnknownClass, UnknownStart }

/// <summary>Resultado das regras para um pacote. <see cref="Kept"/> é a versão mais nova que fica.</summary>
public sealed record DriverDecision(DriverPackage Package, DriverReason Reason, DriverPackage? Kept, IReadOnlyList<DriverDoubt> Doubts)
{
    public bool IsOffered => Reason == DriverReason.Offered;
    /// <summary>Oferecido sem nenhuma dúvida: pode vir marcado.</summary>
    public bool IsRecommended => IsOffered && Doubts.Count == 0;
}

/// <summary>Regras que decidem se um pacote pode ser oferecido para remoção. Na dúvida, o pacote fica.</summary>
public static class DriverRules
{
    private static readonly Regex PublishedRx = new(@"\Aoem[0-9]{1,5}\.inf\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PackageIdRx = new(@"\A(?<inf>.+\.inf)_(?<arch>[a-z0-9]+)_[0-9a-f]{8,}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // classes ligadas à inicialização, ao armazenamento, ao firmware e à segurança
    private static readonly HashSet<string> CriticalGuids = new(StringComparer.OrdinalIgnoreCase)
    {
        "4d36e97b-e325-11ce-bfc1-08002be10318", // SCSIAdapter
        "4d36e96a-e325-11ce-bfc1-08002be10318", // HDC
        "4d36e967-e325-11ce-bfc1-08002be10318", // DiskDrive
        "4d36e965-e325-11ce-bfc1-08002be10318", // CDROM
        "4d36e969-e325-11ce-bfc1-08002be10318", // FDC
        "4d36e980-e325-11ce-bfc1-08002be10318", // FloppyDisk
        "4d36e966-e325-11ce-bfc1-08002be10318", // Computer
        "71a27cdd-812a-11d0-bec7-08002be2092f", // Volume
        "533c5b84-ec70-11d2-9505-00c04f79deaf", // VolumeSnapshot
        "50127dc3-0f36-415e-a6cc-4cb3be910b65", // Processor
        "f2e7dd72-6468-4e36-b6f1-6488f42c1b52", // Firmware
        "d94ee5d8-d189-4994-83d2-f68d7d41b0e6", // SecurityDevices
        "a0a588a4-c46f-4b37-b7ea-c82fe89870c6"  // SDHost
    };

    private static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SCSIAdapter", "HDC", "DiskDrive", "CDROM", "FDC", "FloppyDisk", "Computer", "Volume", "VolumeSnapshot", "Processor", "Firmware", "SecurityDevices",
        "SDHost", "MTD", "SmrDisk", "SmrVolume", "ScmDisk", "ScmVolume", "PnpPrinters", "LegacyDriver",
        // filtros de sistema de arquivos: não aparecem ligados a dispositivos
        "ActivityMonitor", "Undelete", "AntiVirus", "Replication", "ContinuousBackup", "ContentScreener", "QuotaManagement", "SystemRecovery",
        "CFSMetadataServer", "HSM", "Compression", "Encryption", "Virtualization", "PhysicalQuotaManagement", "OpenFileBackup", "SecurityEnhancer",
        "CopyProtection", "FSFilterTop", "FSFilterBottom", "FSFilterSystem", "Infrastructure"
    };

    private static readonly HashSet<string> ExtensionGuids = new(StringComparer.OrdinalIgnoreCase)
    {
        "e2f84ce7-8efa-411c-aa69-97454ca4cb57", // Extension
        "5c4c3332-344d-483c-8739-259e934c9cc8"  // SoftwareComponent
    };

    // chipset, impressoras e pilha de rede: oferece, mas nunca marcado
    private static readonly HashSet<string> SensitiveNames = new(StringComparer.OrdinalIgnoreCase) { "System", "Printer", "NetService", "NetTrans", "NetClient" };

    private static readonly HashSet<string> CommonNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Display", "Media", "Net", "HIDClass", "USB", "USBDevice", "Bluetooth", "Image", "Camera", "Keyboard", "Mouse", "Monitor", "Ports", "Biometric",
        "Sensor", "SmartCardReader", "WPD", "Modem", "Battery", "SoftwareDevice", "AudioEndpoint", "AudioProcessingObject", "XnaComposite", "AndroidUsbDeviceClass"
    };

    /// <summary>Só aceita oemNN.inf: nunca caminho, curinga ou outro argumento.</summary>
    public static bool IsValidPublishedName(string? name) => name is not null && PublishedRx.IsMatch(name);

    public static List<DriverDecision> Evaluate(IReadOnlyList<DriverPackage> packages, DriverUsage usage)
        => packages.Select(p => Decide(p, packages, usage)).ToList();

    private static DriverDecision Decide(DriverPackage p, IReadOnlyList<DriverPackage> all, DriverUsage usage)
    {
        DriverDecision Keep(DriverReason reason, DriverPackage? kept = null) => new(p, reason, kept, []);

        if (!IsValidPublishedName(p.PublishedName) || all.Count(o => o.PublishedName.Equals(p.PublishedName, StringComparison.OrdinalIgnoreCase)) != 1)
            return Keep(DriverReason.InvalidName);
        if (usage.IsInstalled(p)) return Keep(DriverReason.InUse);
        if (usage.PreferredInfs.Contains(p.PublishedName)) return Keep(DriverReason.Preferred);
        if (IsMicrosoft(p)) return Keep(DriverReason.Microsoft);
        if (IsExtensionOrComponent(p)) return Keep(DriverReason.ExtensionOrComponent);
        if (CriticalGuids.Contains(TrimGuid(p.ClassGuid)) || CriticalNames.Contains(p.ClassName)) return Keep(DriverReason.CriticalClass);
        if (p.BootStart == true) return Keep(DriverReason.BootStart);
        if (!usage.RegistryChecked) return Keep(DriverReason.UsageUnknown);
        if (!IsComplete(p)) return Keep(DriverReason.IncompleteData);

        var siblings = all.Where(o => !ReferenceEquals(o, p) && IsComplete(o) && SameDriver(o, p)).ToList();
        var newer = siblings.Where(o => IsNewer(o, p)).ToList();
        if (newer.Count == 0) return Keep(siblings.Any(o => !IsNewer(p, o)) ? DriverReason.UncertainOrder : DriverReason.NoNewerVersion);

        // fica a que está em uso; sem nenhuma em uso, a mais nova
        var kept = newer.OrderByDescending(usage.IsInstalled).ThenByDescending(o => o.Date).ThenByDescending(o => o.Version).First();

        var doubts = new List<DriverDoubt>();
        if (!usage.DevicesChecked) doubts.Add(DriverDoubt.DevicesNotChecked);
        if (!usage.IsInstalled(kept)) doubts.Add(DriverDoubt.ReplacementNotInUse);
        if (SensitiveNames.Contains(p.ClassName)) doubts.Add(DriverDoubt.SensitiveClass);
        else if (!CommonNames.Contains(p.ClassName)) doubts.Add(DriverDoubt.UnknownClass);
        if (p.BootStart is null) doubts.Add(DriverDoubt.UnknownStart);
        return new DriverDecision(p, DriverReason.Offered, kept, doubts);
    }

    /// <summary>O pacote escolhido continua sendo o mesmo e continua podendo sair, segundo uma leitura nova.</summary>
    public static bool StillOffered(DriverPackage chosen, IEnumerable<DriverDecision> fresh)
        => fresh.Any(d => d.IsOffered
                          && d.Package.PublishedName.Equals(chosen.PublishedName, StringComparison.OrdinalIgnoreCase)
                          && d.Package.StoreFolder.Equals(chosen.StoreFolder, StringComparison.OrdinalIgnoreCase)
                          && SameDriver(d.Package, chosen) && d.Package.Date == chosen.Date && Equals(d.Package.Version, chosen.Version));

    /// <summary>
    /// Mais novo só quando data e versão concordam. O Windows compara a data primeiro; se a versão aponta para o outro lado, a ordem é incerta.
    /// </summary>
    public static bool IsNewer(DriverPackage a, DriverPackage b)
    {
        if (a.Date is not { } da || b.Date is not { } db || a.Version is null || b.Version is null) return false;
        var date = da.CompareTo(db);
        var version = a.Version.CompareTo(b.Version);
        return date >= 0 && version >= 0 && (date > 0 || version > 0);
    }

    private static bool SameDriver(DriverPackage a, DriverPackage b)
        => a.OriginalName.Equals(b.OriginalName, StringComparison.OrdinalIgnoreCase)
           && NormalizeProvider(a.Provider).Equals(NormalizeProvider(b.Provider), StringComparison.OrdinalIgnoreCase)
           && TrimGuid(a.ClassGuid).Equals(TrimGuid(b.ClassGuid), StringComparison.OrdinalIgnoreCase)
           && Architecture(a).Equals(Architecture(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Tem tudo o que a comparação precisa, e a pasta é mesmo a do INF informado.</summary>
    private static bool IsComplete(DriverPackage p)
        => p.OriginalName.Length > 0 && p.Provider.Trim().Length > 0 && Guid.TryParse(p.ClassGuid, out _) && p.Date is not null && p.Version is not null
           && PackageIdRx.Match(p.PackageId) is { Success: true } m && m.Groups["inf"].Value.Equals(p.OriginalName, StringComparison.OrdinalIgnoreCase);

    private static bool IsMicrosoft(DriverPackage p)
        => p.Provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) || p.Provider.Trim().Equals("Xbox", StringComparison.OrdinalIgnoreCase)
           || p.Provider.Trim().Equals("Windows", StringComparison.OrdinalIgnoreCase) || p.Signer.Trim().Equals("Microsoft Windows", StringComparison.OrdinalIgnoreCase);

    private static bool IsExtensionOrComponent(DriverPackage p)
        => p.ExtensionId.Length > 0 || ExtensionGuids.Contains(TrimGuid(p.ClassGuid))
           || p.ClassName.Equals("Extension", StringComparison.OrdinalIgnoreCase) || p.ClassName.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase);

    private static string Architecture(DriverPackage p) => PackageIdRx.Match(p.PackageId) is { Success: true } m ? m.Groups["arch"].Value : "";
    private static string NormalizeProvider(string s) => Regex.Replace(s.Trim(), @"\s+", " ");
    private static string TrimGuid(string s) => s.Trim().Trim('{', '}');
}

/// <summary>Leitura do que o pnputil, os INFs e o registro devolvem. Nada aqui depende do idioma do Windows.</summary>
public static class DriverParsing
{
    private static readonly Regex StoreFolderRx = new(@"\\DriverStore\\FileRepository\\([^\\/""]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DriverVerRx = new(@"^[ \t]*DriverVer[ \t]*=[ \t]*([^;\r\n]*)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex StartTypeRx = new(@"^[ \t]*StartType[ \t]*=[ \t]*([^;\r\n]*)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>pnputil /enum-drivers /format xml. Devolve null se não for esse XML.</summary>
    public static List<DriverPackage>? ParseDrivers(string xml)
    {
        if (Load(xml) is not { } root) return null;
        var list = new List<DriverPackage>();
        foreach (var d in root.Elements("Driver"))
        {
            var (date, version) = ParseDriverVersion(Text(d, "DriverVersion"));
            list.Add(new DriverPackage
            {
                PublishedName = ((string?)d.Attribute("DriverName") ?? "").Trim(),
                OriginalName = Text(d, "OriginalName"),
                Provider = Text(d, "ProviderName"),
                ClassName = Text(d, "ClassName"),
                ClassGuid = Text(d, "ClassGuid"),
                Signer = Text(d, "SignerName"),
                ExtensionId = Text(d, "ExtensionId"),
                Date = date,
                Version = version
            });
        }
        return list;
    }

    /// <summary>pnputil /enum-devices /drivers /format xml, que inclui os dispositivos desconectados. False se não houver nenhum dispositivo.</summary>
    public static bool ParseDevices(string xml, DriverUsage usage)
    {
        if (Load(xml) is not { } root) return false;
        var any = false;
        foreach (var d in root.Elements("Device"))
        {
            any = true;
            var installed = new List<string> { Text(d, "DriverName") };
            installed.AddRange(d.Elements("ExtensionDriverNames").Elements("DriverName").Select(e => e.Value.Trim()));
            foreach (var m in d.Elements("MatchingDrivers").Elements("DriverName"))
            {
                var inf = ((string?)m.Attribute("DriverName") ?? "").Trim();
                var status = Text(m, "Status").Split('/', StringSplitOptions.TrimEntries);
                if (status.Contains("Installed", StringComparer.OrdinalIgnoreCase)) installed.Add(inf);
                // só "Outranked" garante que o pacote perdeu para outro; qualquer outro estado conta como preferido
                else if (!status.Contains("Outranked", StringComparer.OrdinalIgnoreCase) && inf.Length > 0) usage.PreferredInfs.Add(inf);
            }
            var name = Text(d, "DeviceDescription");
            foreach (var inf in installed.Where(i => i.Length > 0))
            {
                usage.InstalledInfs.Add(inf);
                if (name.Length > 0) usage.DeviceNames.TryAdd(inf, name);
            }
        }
        return any;
    }

    /// <summary>"07/22/2026 1.4.5.7" (pnputil) ou "07/22/2026,1.4.5.7" (INF): mês/dia/ano em qualquer idioma.</summary>
    public static (DateTime? Date, Version? Version) ParseDriverVersion(string? text)
    {
        var parts = (text ?? "").Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
        DateTime? date = null;
        Version? version = null;
        foreach (var part in parts)
        {
            if (part.Contains('/') || part.Contains('-'))
            {
                if (DateTime.TryParseExact(part, ["MM/dd/yyyy", "M/d/yyyy", "MM-dd-yyyy", "M-d-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) date = d;
            }
            else version ??= ParseVersion(part);
        }
        return (date, version);
    }

    /// <summary>Valor de DriverVer no INF. Mais de um valor diferente: vazio, para não escolher errado.</summary>
    public static string DriverVerLine(string infText)
    {
        var values = DriverVerRx.Matches(infText).Select(m => m.Groups[1].Value.Trim()).Distinct().ToList();
        return values.Count == 1 ? values[0] : "";
    }

    private static Version? ParseVersion(string s)
    {
        var numbers = s.Split('.');
        if (numbers.Length > 4) return null;
        var v = new int[4];
        for (var i = 0; i < numbers.Length; i++)
            if (!int.TryParse(numbers[i], NumberStyles.None, CultureInfo.InvariantCulture, out v[i])) return null;
        return new Version(v[0], v[1], v[2], v[3]);
    }

    /// <summary>Nome da pasta da FileRepository dentro de um caminho de serviço ou de impressora; vazio se não houver.</summary>
    public static string PackageIdFromPath(string? path) => StoreFolderRx.Match(path ?? "") is { Success: true } m ? m.Groups[1].Value : "";

    /// <summary>True se algum serviço do INF tem StartType 0 (boot); null se algum valor não pôde ser entendido.</summary>
    public static bool? HasBootStart(string infText)
    {
        var unknown = false;
        foreach (Match m in StartTypeRx.Matches(infText))
        {
            var value = m.Groups[1].Value.Trim().Trim('"');
            if (value.Length > 2 && value[0] == '%' && value[^1] == '%')
            {
                var token = Regex.Match(infText, @"^[ \t]*" + Regex.Escape(value[1..^1]) + @"[ \t]*=[ \t]*""?([^"";\r\n]*)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
                value = token.Success ? token.Groups[1].Value.Trim() : "";
            }
            var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            if (!int.TryParse(hex ? value[2..] : value, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out var n)) unknown = true;
            else if (n == 0) return true;
        }
        return unknown ? null : false;
    }

    private static XElement? Load(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root;
            return root?.Name.LocalName == "PnpUtil" ? root : null;
        }
        catch (XmlException) { return null; }
    }

    private static string Text(XElement e, string name) => ((string?)e.Element(name) ?? "").Trim();
}
