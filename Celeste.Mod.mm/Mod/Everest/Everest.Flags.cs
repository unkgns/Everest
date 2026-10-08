using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Celeste.Mod {
    public static partial class Everest {
        public static class Flags {
            /// <summary>
            /// Is the game running on XNA - always false on .NET Core Everest.
            /// </summary>
            [Obsolete("`IsXNA` is always false on Everest Core")]
            public static bool IsXNA => false;

            /// <summary>
            /// Is the game running on FNA - always true on .NET Core Everest.
            /// </summary>
            [Obsolete("`IsFNA` is always true on Everest Core")]
            public static bool IsFNA => true;

            /// <summary>
            /// Is the vanilla install running on XNA?
            /// </summary>
            public static bool VanillaIsXNA { get; private set; }

            /// <summary>
            /// Is the vanilla install running on FNA?
            /// </summary>
            public static bool VanillaIsFNA { get; private set; }

            /// <summary>
            /// Is Everest running without a window?
            /// </summary>
            public static bool IsHeadless { get; internal set; }

            /// <summary>
            /// Whether the environment (platform, ...) can launch external processes.  false on horiz,
            /// which has no process creation API: the splash screen, the self-updater, game
            /// restart/relaunch and "open in an external program" helpers are unavailable there and
            /// each of them is skipped with a log instead of failing inside System.Diagnostics.Process.
            /// </summary>
            internal static bool SupportsExternalProcesses =>
                MonoMod.Utils.PlatformDetection.OS != MonoMod.Utils.OSKind.Horiz;

            /// <summary>
            /// Whether the Discord Game SDK can be loaded.  It is a native library (and needs a live
            /// Discord client plus network) that the horiz payload does not ship, so the target skips
            /// the attempt instead of provoking a native-library miss and a detailed exception dump
            /// during boot.  Desktop platforms keep it; the web port has no Discord support at all.
            /// </summary>
            internal static bool SupportsDiscordSDK =>
                MonoMod.Utils.PlatformDetection.OS != MonoMod.Utils.OSKind.Horiz;

            /// <summary>
            /// Whether Steamworks (`steam_api`) can be loaded.  It is a desktop native library (requiring
            /// a running Steam client) that the horiz payload does not ship, so Steam installs of Celeste
            /// skip `SteamAPI` / `SteamApps` initialization there instead of failing with a native-library
            /// miss or writing a spurious "Steam not found!" error log on boot.
            /// </summary>
            internal static bool SupportsSteamworks =>
                MonoMod.Utils.PlatformDetection.OS != MonoMod.Utils.OSKind.Horiz;

            /// <summary>
            /// Whether FMOD Studio Live Update can be requested.  It needs the Live Update runtime
            /// (fmodL / fmodstudioL) plus a TCP connection to an FMOD Studio editor; the horiz payload
            /// talks to FMOD through the fauxmod bridge, which links the release runtime only.  The
            /// menu option is therefore hidden there and a stale setting can never set
            /// INITFLAGS.LIVEUPDATE.
            /// </summary>
            internal static bool SupportsFMODLiveUpdate =>
                MonoMod.Utils.PlatformDetection.OS != MonoMod.Utils.OSKind.Horiz;

            /// <summary>
            /// Whether FNA3D's exclusive fullscreen switch can do anything.  It is a D3D11 (Windows)
            /// renderer knob; on horiz the game renders through the OpenGL ES / Vulkan backend, so the
            /// option
            /// would only set an environment variable that nothing reads.
            /// </summary>
            internal static bool SupportsExclusiveFullscreen =>
                MonoMod.Utils.PlatformDetection.OS != MonoMod.Utils.OSKind.Horiz;

            /// <summary>
            /// Whether <see cref="FileSystemWatcher"/> can be constructed.  The horiz runtime ships no
            /// inotify implementation: constructing a watcher throws IOException("Not supported"), so
            /// watcher-backed features (mod hot-reload, auto-loading new mod containers, code reload)
            /// are disabled there instead of throwing once per watched folder.
            /// </summary>
            internal static bool SupportsFileSystemWatchers =>
                MonoMod.Utils.PlatformDetection.OS != MonoMod.Utils.OSKind.Horiz;

            private static readonly HashSet<string> _loggedFileWatcherUnsupported = new HashSet<string>();

            /// <summary>
            /// Report, once per feature tag, that file watching is unavailable on this platform.  Used
            /// instead of letting the unsupported FileSystemWatcher construction throw per folder.
            /// </summary>
            internal static void LogFileSystemWatchersUnavailable(string tag, string feature) {
                lock (_loggedFileWatcherUnsupported) {
                    if (!_loggedFileWatcherUnsupported.Add(tag))
                        return;
                }

                Logger.Log(LogLevel.Warn, tag,
                    $"{feature} is unavailable on {MonoMod.Utils.PlatformDetection.OS}: the runtime cannot watch files, so changes are not detected");
            }

            /// <summary>
            /// Is the game running using Mono - always false on .NET Core Everest.
            /// </summary>
            [Obsolete("`IsMono` is always false on Everest Core")]
            public static bool IsMono => false;

            /// <summary>
            /// Should the game avoid creating render targets if possible?
            /// </summary>
            [Obsolete("`AvoidRenderTargets` is always false on Everest Core")]
            public static bool AvoidRenderTargets => false;

            /// <summary>
            /// Does the environment (platform, ...) prefer lazy loading?
            /// </summary>
            [Obsolete("`PreferLazyLoading` is always false on Everest Core")]
            public static bool PreferLazyLoading => false;

            /// <summary>
            /// Does the environment (renderer, framework ,...) prefer threaded GL?
            /// </summary>
            [Obsolete("`PreferThreadedGL` is always false on Everest Core")]
            public static bool PreferThreadedGL => false;

            /// <summary>
            /// Does the environment (platform, ...) support loading runtime mods?
            /// </summary>
            [Obsolete("`SupportRuntimeMods` is always true on Everest Core")]
            public static bool SupportRuntimeMods => true;

            /// <summary>
            /// Does the environment (platform, ...) support updating Everest?
            /// </summary>
            [Obsolete("`SupportUpdatingEverest` is always true on Everest Core")]
            public static bool SupportUpdatingEverest => true;

            internal static void Initialize() {
                // Determine vanilla install type
                string vanillaExe = Path.Combine(PathGame, "orig", "Celeste.exe");
                if (File.Exists(vanillaExe)) {
                    using FileStream stream = File.OpenRead(vanillaExe);
                    using PEReader peReader = new PEReader(stream);
                    MetadataReader metaReader = peReader.GetMetadataReader();

                    VanillaIsFNA = metaReader.AssemblyReferences.Any(handle => metaReader.GetString(metaReader.GetAssemblyReference(handle).Name) == "FNA");
                    VanillaIsXNA = !VanillaIsFNA;
                }
            }
        }
    }
}
