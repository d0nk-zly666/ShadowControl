using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ShadowControl.Hardware.Writers;

/// <summary>
/// Imports and exports Clevo Control Center compatible C:\ComboKey\profile_Fan.xml files
/// and enforces strict 10-point curve validation rules.
/// </summary>
internal static class FanProfileXmlSerializer
{
    public const string DefaultXmlPath = @"C:\ComboKey\profile_Fan.xml";
    public static readonly byte[] StandardTemps = { 35, 40, 45, 50, 60, 65, 70, 80, 90, 100 };
    public static readonly byte[] DefaultDuties = { 0, 30, 40, 45, 50, 60, 70, 80, 90, 100 };

    public static bool TryValidateCurve10(byte[]? duties, string label, out string error)
    {
        if (duties == null || duties.Length != 10)
        {
            error = string.Format("{0} 曲线长度必须为 10。", label);
            return false;
        }

        bool anyNonZero = false;
        for (int i = 0; i < 10; i++)
        {
            if (duties[i] > 100)
            {
                error = string.Format("{0} 节点 {1} 占空比 {2}% 超出 [0..100] 范围。", label, i, duties[i]);
                return false;
            }

            if (duties[i] > 0)
            {
                anyNonZero = true;
            }

            if (i > 0 && duties[i] < duties[i - 1])
            {
                error = string.Format("{0} 曲线必须单调不减：节点 {1} ({2}%) 小于节点 {3} ({4}%)。",
                    label, i, duties[i], i - 1, duties[i - 1]);
                return false;
            }
        }

        if (!anyNonZero)
        {
            error = string.Format("{0} 曲线不允许全 0。", label);
            return false;
        }

        if (duties[8] < 90)
        {
            error = string.Format("{0} 90°C 安全节点占空比 ({1}%) 必须 >= 90%。", label, duties[8]);
            return false;
        }

        if (duties[9] != 100)
        {
            error = string.Format("{0} 100°C 极限节点占空比 ({1}%) 必须等于 100%。", label, duties[9]);
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static string NormalizeModeKey(string mode)
    {
        return (mode ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "performance" or "2" => "performance",
            "entertainment" or "3" => "entertainment",
            "quiet" or "quietplus" or "0" or "4" => "quiet",
            _ => throw new ArgumentException(string.Format("Unsupported power mode '{0}' for fan profile.", mode), nameof(mode)),
        };
    }

    public static string ExportXml(IDictionary<string, (byte[] Cpu, byte[] Gpu)> curves)
    {
        ArgumentNullException.ThrowIfNull(curves);

        var profiles = new[]
        {
            (Index: 0, Name: "quiet", Key: "quiet"),
            (Index: 2, Name: "performance", Key: "performance"),
            (Index: 3, Name: "entertainment", Key: "entertainment"),
        };

        var normalized = new Dictionary<string, (byte[] Cpu, byte[] Gpu)>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in curves)
        {
            normalized[NormalizeModeKey(kv.Key)] = kv.Value;
        }

        var root = new XElement("root");
        foreach (var p in profiles)
        {
            (byte[] Cpu, byte[] Gpu) pair = normalized.TryGetValue(p.Key, out var found)
                ? found
                : ((byte[])DefaultDuties.Clone(), (byte[])DefaultDuties.Clone());

            if (!TryValidateCurve10(pair.Cpu, p.Key + " CPU", out string cpuErr))
            {
                throw new ArgumentException(cpuErr);
            }
            if (!TryValidateCurve10(pair.Gpu, p.Key + " GPU", out string gpuErr))
            {
                throw new ArgumentException(gpuErr);
            }

            var profileElem = new XElement("Profile",
                new XAttribute("ProfileIndex", p.Index),
                new XAttribute("Name", p.Name),
                new XAttribute("PowerModeID", p.Index),
                new XAttribute("FanID", p.Index));

            for (int fanMod = 0; fanMod <= 1; fanMod++)
            {
                byte[] duties = fanMod == 0 ? pair.Cpu : pair.Gpu;
                for (int idx = 0; idx < 10; idx++)
                {
                    profileElem.Add(new XElement("CustomFan",
                        new XAttribute("FanModule", fanMod),
                        new XAttribute("index", idx),
                        new XAttribute("duty", duties[idx]),
                        new XAttribute("temp", StandardTemps[idx])));
                }
            }

            root.Add(profileElem);
        }

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            OmitXmlDeclaration = false,
        };
        using var ms = new MemoryStream();
        using (var xw = XmlWriter.Create(ms, settings))
        {
            doc.Save(xw);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static IDictionary<string, (byte[] Cpu, byte[] Gpu)> ImportXml(string xmlContent)
    {
        if (string.IsNullOrWhiteSpace(xmlContent))
        {
            throw new ArgumentException("XML 内容为空。", nameof(xmlContent));
        }

        XDocument doc = XDocument.Parse(xmlContent);
        XElement root = doc.Root ?? throw new InvalidDataException("XML 缺少 <root> 节点。");

        var result = new Dictionary<string, (byte[] Cpu, byte[] Gpu)>(StringComparer.OrdinalIgnoreCase);
        foreach (XElement prof in root.Elements("Profile"))
        {
            string? rawName = prof.Attribute("Name")?.Value ?? prof.Attribute("ProfileIndex")?.Value;
            if (string.IsNullOrWhiteSpace(rawName))
            {
                continue;
            }

            string key = NormalizeModeKey(rawName);
            var cpu = (byte[])DefaultDuties.Clone();
            var gpu = (byte[])DefaultDuties.Clone();

            foreach (XElement node in prof.Elements("CustomFan"))
            {
                int fanMod = (int?)node.Attribute("FanModule") ?? -1;
                int index = (int?)node.Attribute("index") ?? -1;
                int duty = (int?)node.Attribute("duty") ?? -1;
                if (index < 0 || index >= 10 || duty < 0 || duty > 100)
                {
                    throw new InvalidDataException(string.Format("无效曲线节点: FanModule={0}, index={1}, duty={2}", fanMod, index, duty));
                }

                if (fanMod == 0) cpu[index] = (byte)duty;
                else if (fanMod == 1) gpu[index] = (byte)duty;
            }

            if (!TryValidateCurve10(cpu, key + " CPU", out string cpuErr))
            {
                throw new InvalidDataException(cpuErr);
            }
            if (!TryValidateCurve10(gpu, key + " GPU", out string gpuErr))
            {
                throw new InvalidDataException(gpuErr);
            }

            result[key] = (cpu, gpu);
        }

        if (result.Count == 0)
        {
            throw new InvalidDataException("XML 中未包含有效的 <Profile> 风扇曲线配置。");
        }

        return result;
    }

    public static void SyncSingleModeToDisk(string powerMode, byte[] cpuDuties10, byte[] gpuDuties10, string path = DefaultXmlPath)
    {
        string key = NormalizeModeKey(powerMode);
        IDictionary<string, (byte[] Cpu, byte[] Gpu)> map;

        if (File.Exists(path))
        {
            try
            {
                map = ImportXml(File.ReadAllText(path));
            }
            catch
            {
                map = new Dictionary<string, (byte[] Cpu, byte[] Gpu)>(StringComparer.OrdinalIgnoreCase);
            }
        }
        else
        {
            map = new Dictionary<string, (byte[] Cpu, byte[] Gpu)>(StringComparer.OrdinalIgnoreCase);
        }

        map[key] = ((byte[])cpuDuties10.Clone(), (byte[])gpuDuties10.Clone());
        string xml = ExportXml(map);

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllText(path, xml);
    }
}
