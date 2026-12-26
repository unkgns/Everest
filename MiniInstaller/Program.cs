using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace MiniInstaller {
    public static partial class Program {
        private static class NativeSplash {
            private static bool _initialized;
            private static unsafe delegate* unmanaged[Cdecl]<byte*, void> _message;

            private static unsafe void EnsureLoaded() {
                if (_initialized)
                    return;
                _initialized = true;
                if (!Globals.IsHoriz)
                    return;
                if (!NativeLibrary.TryLoad("yatsu", typeof(Program).Assembly, null, out nint handle))
                    return;
                if (NativeLibrary.TryGetExport(handle, "startup_splash_message", out nint msgPtr))
                    _message = (delegate* unmanaged[Cdecl]<byte*, void>) msgPtr;
            }

            public static unsafe void Send(string message) {
                EnsureLoaded();
                if (_message == null || string.IsNullOrEmpty(message))
                    return;
                nint utf8 = Marshal.StringToCoTaskMemUTF8(message);
                try {
                    _message((byte*) utf8);
                } finally {
                    Marshal.FreeCoTaskMem(utf8);
                }
            }

            public static void Progress(int done, int total, string status) {
                if (!Globals.IsHoriz)
                    return;
                Send($"#progress{done};{total}");
                if (!string.IsNullOrEmpty(status))
                    Send($"#status{status}");
            }
        }

        public static int Main(string[] args) {
            // Forward to MonoModRules
            AppDomain.CurrentDomain.SetData("Everest_IsHeadless", args.Contains("headless"));

            if (args.Length == 0) return StandardMode(args);
            if (args[0] == "--fastmode") return FastMode(args);
            return StandardMode(args);
        }

        public static bool Init() {
            if (Type.GetType("Mono.Runtime") != null) {
                Console.WriteLine("MiniInstaller is unable to run under mono!");
                return false;
            }

            // Set working directory
            Directory.SetCurrentDirectory(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!);

            if (!Globals.SetupPaths()) {
                // setting up paths failed (Celeste.exe was not found).
                return false;
            }
            
            Globals.DetermineInstallPlatform();

            // .NET hates it when strong-named dependencies get updated.
            AppDomain.CurrentDomain.AssemblyResolve += (asmSender, asmArgs) => {
                AssemblyName asmName = new AssemblyName(asmArgs.Name);
                if (!asmName.Name.StartsWith("Mono.Cecil"))
                    return null;

                Assembly asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(other => other.GetName().Name == asmName.Name);
                if (asm != null)
                    return asm;

                if (Globals.PathUpdate != null) {
                    string candidate = Path.Combine(Globals.PathGame, asmName.Name + ".dll");
                    if (File.Exists(candidate))
                        return Assembly.LoadFrom(candidate);
                    return Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(Globals.PathUpdate), asmName.Name + ".dll"));
                }

                return null;
            };

            return true;
        }

        public static int StandardMode(string[] args) {
            if (!Init()) {
                if (Globals.IsHoriz)
                    NativeSplash.Send("#statusCeleste not found");
                return 1;
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                if (WindowsElevationRequest.HandlePostElevationBackup(args)) return 0;
            }

            Console.WriteLine("Everest MiniInstaller");

            using Logger.DisposableTuple _ = Logger.SetupLogger();
            try {
                NativeSplash.Progress(0, 7, "Backing up vanilla Celeste...");
                InGameUpdaterHelper.WaitForGameExit();
                InGameUpdaterHelper.EnsureGameIsWriteable();

                BackUp.Backup();

                NativeSplash.Progress(1, 7, "Deploying Everest files...");
                InGameUpdaterHelper.MoveFilesFromUpdate();

                string iconPath = Path.Combine(Globals.PathGame, "Celeste-icon.png");
                if (File.Exists(iconPath)) {
                    if (Globals.Platform == Globals.InstallPlatform.MacOS && !File.Exists(Path.Combine(Globals.PathGame, "Celeste.png")))
                        File.Move(iconPath, Path.Combine(Globals.PathGame, "Celeste.png"));
                    else
                        File.Delete(iconPath);
                }

                LibAndDepHandling.DeleteSystemLibs();
                LibAndDepHandling.SetupNativeLibs();
                LibAndDepHandling.CopyControllerDB();

                if (Directory.Exists(Globals.PathMiniInstallerWorkspace)) {
                    Logger.LogLine("MiniInstaller workspace already exists, cleaning before continuing.");
                    Directory.Delete(Globals.PathMiniInstallerWorkspace, recursive: true);
                }

                Directory.CreateDirectory(Globals.PathMiniInstallerWorkspace);

                string moddedCeleste = Path.Combine(Globals.PathMiniInstallerWorkspace, "Celeste.dll");
                string moddedFNA = Path.Combine(Globals.PathMiniInstallerWorkspace, "FNA.dll");
                string hookGenTempOutput = Path.Combine(Globals.PathMiniInstallerWorkspace, "MMHOOK_" + Path.ChangeExtension(Path.GetFileName(Globals.PathCelesteExe), ".dll"));
                string tempAppHost = Path.ChangeExtension(moddedCeleste, ".exe");

                DepCalls.LoadModders();

                string libFNA = Path.Combine(Globals.PathGame, Path.Combine("everest-lib", "FNA.dll"));

                // DepCalls.ConvertToNETCore also converts dependencies; if vanilla is FNA, then the FNA.dll in "orig"
                // will also be copied to the workspace
                // (as Backup.Backup applies patch libraries, the FNA.dll in orig will be the copy from "lib-vanilla")
                NativeSplash.Progress(2, 7, "Converting Celeste and FNA to .NET...");
                DepCalls.ConvertToNETCore(Path.Combine(Globals.PathOrig, "Celeste.exe"), moddedCeleste);

                // Always bring FNA from "everest-lib"
                // XNA Celeste does not ship with FNA.dll, and the "lib-vanilla" version may differ from the one in "everest-lib"
                DepCalls.ConvertToNETCore(libFNA, moddedFNA);

                string everestModDLL = Path.ChangeExtension(Globals.PathCelesteExe, ".Mod.mm.dll");
                string[] mods = new string[] { Globals.PathEverestLib, everestModDLL };

                NativeSplash.Progress(3, 7, "Patching FNA.dll...");
                DepCalls.RunMonoMod(moddedFNA, dllPaths: mods); // We need to patch some methods in FNA as well
                NativeSplash.Progress(4, 7, "Patching Celeste.dll...");
                DepCalls.RunMonoMod(moddedCeleste, dllPaths: mods);

                NativeSplash.Progress(5, 7, "Generating MMHOOK_Celeste.dll...");
                DepCalls.RunHookGen(moddedCeleste, moddedCeleste);
                DepCalls.RunMonoMod(hookGenTempOutput, dllPaths: mods); // We need to fix some MonoMod crimes, so relink it against the legacy MonoMod layer

                string srcEverestXml = Path.ChangeExtension(Globals.PathCelesteExe, ".Mod.mm.xml")!;
                string srcCelesteXml = Path.ChangeExtension(Globals.PathCelesteExe, ".xml")!;
                string tempCelesteXml = Path.Combine(Globals.PathMiniInstallerWorkspace, "Celeste.xml");
                bool combineXmlDoc = Globals.Platform != Globals.InstallPlatform.Horiz &&
                    File.Exists(srcEverestXml) && File.Exists(srcCelesteXml);
                if (combineXmlDoc) {
                    string tempEverestXml = Path.Combine(Globals.PathMiniInstallerWorkspace, "Celeste.Mod.mm.xml");
                    File.Copy(srcEverestXml, tempEverestXml, overwrite: true);
                    File.Copy(srcCelesteXml, tempCelesteXml, overwrite: true);
                    XmlDoc.CombineXMLDoc(tempEverestXml, tempCelesteXml);
                }

                // Everything went well, copy files over, prepare the apphost and clean the workspace
                NativeSplash.Progress(6, 7, "Finalizing installation...");
                string hookGenOutput = Path.Combine(Globals.PathGame, "MMHOOK_" + Path.ChangeExtension(Path.GetFileName(Globals.PathCelesteExe), ".dll"));
                MiscUtil.MoveExecutable(moddedFNA, Path.Combine(Globals.PathGame, "FNA.dll"));
                MiscUtil.MoveExecutable(hookGenTempOutput, hookGenOutput);
                MiscUtil.MoveExecutable(moddedCeleste, Globals.PathEverestDLL);
                if (combineXmlDoc)
                    File.Copy(tempCelesteXml, srcCelesteXml, overwrite: true);
                LibAndDepHandling.CreateRuntimeConfigFiles(Globals.PathEverestDLL, new string[] { everestModDLL, hookGenOutput });
                LibAndDepHandling.SetupAppHosts(Globals.PathCelesteExe, Globals.PathEverestDLL, Globals.PathEverestDLL);

                Directory.Delete(Globals.PathMiniInstallerWorkspace, recursive: true);

                if (Globals.Platform == Globals.InstallPlatform.Horiz) {
                    if (Directory.Exists(Globals.PathEverestLib))
                        Directory.Delete(Globals.PathEverestLib, recursive: true);
                    Logger.LogLine("Everest installed successfully.");
                    NativeSplash.Progress(7, 7, "Everest installed");
                } else if (Globals.PathUpdate != null) {
                    // If we're updating, start the game. Otherwise, close the window.
                    InGameUpdaterHelper.StartGame();
                }

            } catch (Exception e) {
                string msg = e.ToString();
                Logger.LogLine("");
                Logger.LogErr(msg);
                Logger.LogErr("");
                Logger.LogErr("Installing Everest failed.");
                if (msg.Contains("--->")) Logger.LogErr("Please review the error after the '--->' to see if you can fix it on your end.");
                Logger.LogErr("");
                Logger.LogErr("If you need help, please create a new issue on GitHub @ https://github.com/EverestAPI/Everest");
                Logger.LogErr("or join the #modding_help channel on Discord (invite in the repo).");
                Logger.LogErr("Make sure to upload your log file.");
                if (Globals.IsHoriz)
                    NativeSplash.Send("#statusInstallation failed");
                return 1;

            } finally {
                // Let's not pollute <insert installer name here>.
                Environment.SetEnvironmentVariable("MONOMOD_DEPDIRS", "");
                Environment.SetEnvironmentVariable("MONOMOD_MODS", "");
                Environment.SetEnvironmentVariable("MONOMOD_DEPENDENCY_MISSING_THROW", "");
                if (Globals.IsHoriz && !string.IsNullOrEmpty(Globals.PathTmp) && Directory.Exists(Globals.PathTmp)) {
                    try {
                        Directory.Delete(Globals.PathTmp, recursive: true);
                    } catch { }
                }
            }

            return 0;
        }

        /// <summary>
        /// Fast mode serves as a way to speed up development environments,
        /// allowing disabling most parts of the installation process to only focus on the ones
        /// where changes are relevant.
        ///
        /// Its five flags are:
        /// "maingame": Runs MonoMod.Patcher with the Celeste.exe from orig and moves it to the celeste.dll
        /// "fna": Runs MonoMod.Patcher with FNA.dll
        /// "hookgen": Runs MonoMod.HookGen with the present dll, then runs MonoMod.Patcher on it to relink the HEM
        /// "apphost": Only if "maingame" is also present, forces the regeneration of an apphost and runtime config files
        /// "xmldoc": Only if "xmldoc" is also present, combines xmldocs
        /// </summary>
        public static int FastMode(string[] args) {
            bool doMainGame = false;
            bool coreGameCacheRegen = false;
            bool doFNA = false;
            bool doHookGen = false;
            bool doAppHost = false;
            bool doXmlDoc = false;
            if (args.Length == 1) {
                doMainGame = true;
                doFNA = true;
                doHookGen = true;
                doAppHost = true;
                doXmlDoc = true;
            } else {
                doMainGame = args.Contains("maingame");
                coreGameCacheRegen = args.Contains("coreifier-invalidate-cache");
                doFNA = args.Contains("fna");
                doHookGen = args.Contains("hookgen");
                doAppHost = args.Contains("apphost");
                doXmlDoc = args.Contains("xmldoc");
            }

            try {
                if (!Init()) return 1;
                Console.WriteLine("Everest MiniInstaller - FastMode");

                using Logger.DisposableTuple _ = Logger.SetupLogger();

                Globals.DetermineInstallPlatform();

                if (!Directory.Exists(Globals.PathOrig)) {
                    Logger.LogErr("FastMode is unsupported from a fresh installation, run miniinstaller normally first.");
                    return 1;
                }

                DepCalls.LoadModders();

                string everestModDLL = Path.ChangeExtension(Globals.PathCelesteExe, ".Mod.mm.dll");
                string[] mods = new string[] { Globals.PathEverestLib, everestModDLL };

                string coreGameCacheFile = Path.ChangeExtension(Globals.PathCelesteExe, ".CoreGameCache.dll");

                if (doMainGame && !File.Exists(coreGameCacheFile))
                    coreGameCacheRegen = true;

                if (coreGameCacheRegen && File.Exists(coreGameCacheFile))
                    File.Delete(coreGameCacheFile);

                if (coreGameCacheRegen) {
                    // We really only need to coreify celeste
                    DepCalls.ConvertToNETCoreSingle(Path.Combine(Globals.PathOrig, "Celeste.exe"), coreGameCacheFile);
                }

                if (doFNA) {
                    DepCalls.RunMonoMod(Path.Combine(Globals.PathEverestLib, "FNA.dll"), Path.Combine(Globals.PathGame, "FNA.dll"), dllPaths: mods); // We need to patch some methods in FNA as well
                }

                if (doMainGame) {
                    DepCalls.RunMonoMod(coreGameCacheFile, Globals.PathEverestDLL, dllPaths: mods);
                }

                // This should never change no matter the current settings
                string hookGenOutput = Path.Combine(Globals.PathGame, "MMHOOK_" + Path.ChangeExtension(Path.GetFileName(Globals.PathCelesteExe), ".dll"));
                if (doHookGen) {
                    DepCalls.RunHookGen(Globals.PathEverestDLL, Globals.PathCelesteExe);
                    DepCalls.RunMonoMod(hookGenOutput, dllPaths: mods); // We need to fix some MonoMod crimes, so relink it against the legacy MonoMod layer
                }

                if (doMainGame) {
                    // There's usually no reason to do this more than once ever, so don't unless explicitly told
                    // And assembly references changing is also a rare occasion, so skip it as well
                    if (doAppHost) {
                        LibAndDepHandling.CreateRuntimeConfigFiles(Globals.PathEverestDLL, new string[] { everestModDLL, hookGenOutput });
                        LibAndDepHandling.SetupAppHosts(Globals.PathCelesteExe, Globals.PathEverestDLL, Globals.PathEverestDLL);
                    }

                    // Combining xml docs is slow, and most of the time not even required
                    if (doXmlDoc) {
                        XmlDoc.CombineXMLDoc(Path.ChangeExtension(Globals.PathCelesteExe, ".Mod.mm.xml"), Path.ChangeExtension(Globals.PathCelesteExe, ".xml"));
                    }
                }
            } catch (Exception e) {
                string msg = e.ToString();
                Logger.LogLine("");
                Logger.LogErr(msg);
                Logger.LogErr("");
                Logger.LogErr("Installing Everest with FastMode failed.");
                Logger.LogErr($"Settings: ({nameof(doMainGame)}, {nameof(doFNA)}, {nameof(doHookGen)}, {nameof(doAppHost)}) -> ({doMainGame}, {doFNA}, {doHookGen}, {doAppHost})");
                Logger.LogErr("Try rerunning fast mode with more settings enabled, otherwise do a full standard run.");
                return 1;
            } finally {
                Environment.SetEnvironmentVariable("MONOMOD_DEPDIRS", "");
                Environment.SetEnvironmentVariable("MONOMOD_MODS", "");
                Environment.SetEnvironmentVariable("MONOMOD_DEPENDENCY_MISSING_THROW", "");
            }

            return 0;
        }
    }
}
