using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;

namespace MiniInstaller;

public static class MiscUtil {
    
    public static Version GetPEAssemblyVersion(string path) {
        using (FileStream fs = File.OpenRead(path))
        using (PEReader pe = new PEReader(fs))
            return pe.GetMetadataReader().GetAssemblyDefinition().Version;
    }

    public static Dictionary<string, Version> GetPEAssemblyReferences(string path) {
        using (FileStream fs = File.OpenRead(path))
        using (PEReader pe = new PEReader(fs)) {
            MetadataReader meta = pe.GetMetadataReader();

            Dictionary<string, Version> deps = new Dictionary<string, Version>();
            foreach (AssemblyReference asmRef in meta.AssemblyReferences.Select(meta.GetAssemblyReference))
                deps.TryAdd(meta.GetString(asmRef.Name), asmRef.Version);

            return deps;
        }
    }
    
    public static void ParseMonoNativeLibConfig(string configFile, string os, Dictionary<string, string> dllMap, string dllNameScheme) {
        if (!File.Exists(configFile))
            return;

        Logger.LogLine($"Parsing Mono config file {configFile}");

        //Read the config file
        XmlDocument configDoc = new XmlDocument();
        configDoc.Load(configFile);
        foreach (XmlNode node in configDoc.DocumentElement) {
            if (node is not XmlElement dllmapElement || node.Name != "dllmap")
                continue;

            // Check the dllmap entry OS
            if (!dllmapElement.GetAttribute("os").Split(',').Contains(os))
                continue;
    
            // Add an entry to the dllmap
            dllMap[dllmapElement.GetAttribute("target")] = string.Format(dllNameScheme, dllmapElement.GetAttribute("dll"));
        }
    }
    
    public static bool IsSystemLibrary(string file) {
        if (Path.GetExtension(file) != ".dll")
            return false;

        if (Path.GetFileName(file).StartsWith("System.") && !Globals.EverestSystemLibs.Contains(Path.GetFileName(file)))
            return true;

        return new string[] {
            "mscorlib.dll",
            "Mono.Posix.dll",
            "Mono.Security.dll"
        }.Any(name => Path.GetFileName(file).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsSteamworksNet(string file) {
        return Path.GetFileName(file).Equals("Steamworks.NET.dll", StringComparison.OrdinalIgnoreCase);
    }
    // This is not "pure" but I guess it also somewhat fits here
    public static void MoveExecutable(string srcPath, string dstPath) {
        File.Move(srcPath, dstPath, overwrite: true);

        if (Path.GetFullPath(Path.ChangeExtension(srcPath, null)) != Path.GetFullPath(Path.ChangeExtension(dstPath, null))) {
            if (File.Exists(Path.ChangeExtension(srcPath, ".pdb"))) {
                File.Move(Path.ChangeExtension(srcPath, ".pdb"), Path.ChangeExtension(dstPath, ".pdb"), overwrite: true);
            }

            if (File.Exists(Path.ChangeExtension(srcPath, ".mdb"))) {
                File.Move(Path.ChangeExtension(srcPath, ".mdb"), Path.ChangeExtension(dstPath, ".mdb"), overwrite: true);
            }
        }
    }

    public static void EnsureFileIsWriteable(string path) {
        if (!File.Exists(path))
            return;

        if ((File.GetAttributes(path) & FileAttributes.ReadOnly) == 0)
            return;

        StringBuilder errorMessage = new StringBuilder()
            .Append(Path.GetFileName(path))
            .Append(" is marked as read-only. ");

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            errorMessage.Append("Please remove the read-only attribute from the game folder and its files.");
        else
            errorMessage.Append("Please ensure the user has write permissions to the file.");

        throw new InvalidOperationException(errorMessage.ToString());
    }

    // Copy through FileStream so read-only permissions (e.g. /romfs 0444) are not preserved on destination files.
    public static void CopyFileWritable(string srcPath, string dstPath) {
        string dstDir = Path.GetDirectoryName(dstPath);
        if (!string.IsNullOrEmpty(dstDir) && !Directory.Exists(dstDir))
            Directory.CreateDirectory(dstDir);

        using FileStream src = File.OpenRead(srcPath);
        using FileStream dst = new FileStream(dstPath, FileMode.Create, FileAccess.Write, FileShare.None);
        src.CopyTo(dst);
    }

    // Patch x64-tagged IL-only PE32+ assemblies to ARM64 so ARM64 CoreCLR accepts them.
    public static bool NormalizePEArm64IlOnly(string path) {
        const ushort MachineAmd64 = 0x8664;
        const ushort MachineArm64 = 0xAA64;
        const ushort Pe32PlusMagic = 0x020B;
        const uint ComImageFlagsIlOnly = 0x00000001;
        const uint ComImageFlags32BitMask = 0x00020002;

        byte[] data = File.ReadAllBytes(path);
        if (data.Length < 0x40 || data[0] != (byte) 'M' || data[1] != (byte) 'Z')
            return false;

        int peOff = (int) BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0x3C, 4));
        if (peOff < 0 || peOff + 24 > data.Length ||
            data[peOff] != (byte) 'P' || data[peOff + 1] != (byte) 'E' ||
            data[peOff + 2] != 0 || data[peOff + 3] != 0)
            return false;

        ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(peOff + 4, 2));
        ushort nsec = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(peOff + 6, 2));
        ushort optSize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(peOff + 20, 2));
        int optOff = peOff + 24;
        if (optOff + optSize > data.Length || optSize < 2)
            return false;

        ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(optOff, 2));
        if (machine != MachineAmd64 || magic != Pe32PlusMagic)
            return false;

        int ddOff = optOff + 112;
        if (ddOff + 15 * 8 > optOff + optSize)
            return false;

        uint cliRva = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(ddOff + 14 * 8, 4));
        uint cliSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(ddOff + 14 * 8 + 4, 4));
        if (cliRva == 0 || cliSize < 20)
            return false;

        int secOff = optOff + optSize;
        int cliFileOff = -1;
        for (int i = 0; i < nsec; i++) {
            int entry = secOff + i * 40;
            if (entry + 40 > data.Length)
                break;
            uint vsz = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry + 8, 4));
            uint va = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry + 12, 4));
            uint rsz = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry + 16, 4));
            uint raw = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry + 20, 4));
            uint span = Math.Max(vsz, rsz);
            if (cliRva >= va && cliRva < va + span) {
                cliFileOff = (int) (raw + (cliRva - va));
                break;
            }
        }
        if (cliFileOff < 0 || cliFileOff + 20 > data.Length)
            return false;

        uint corFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(cliFileOff + 16, 4));
        if ((corFlags & ComImageFlagsIlOnly) == 0)
            return false;

        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(peOff + 4, 2), MachineArm64);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(cliFileOff + 16, 4), corFlags & ~ComImageFlags32BitMask);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(optOff + 64, 4), 0);

        string tmpPath = path + ".tmp";
        File.WriteAllBytes(tmpPath, data);
        File.Move(tmpPath, path, overwrite: true);
        Logger.LogLine($"Normalized PE AMD64 -> ARM64: {Path.GetFileName(path)}");
        return true;
    }
}
