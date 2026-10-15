using Mono.Cecil;

namespace Celeste.Mod.Helpers {
    /// <summary>
    /// Cecil's own <see cref="DefaultAssemblyResolver"/> keeps every assembly it resolves open:
    /// the resolved definitions are cached for the lifetime of the module the resolver belongs
    /// to, and each of them holds its file stream until it is disposed. That is fine on desktop,
    /// where a game-level module resolves a handful of assemblies, but the relinker serves two
    /// game-level modules - Celeste.dll (through <c>SharedRelinkModuleMap</c>) and the runtime
    /// rules module, which are never disposed - and resolving a reference inside Celeste.dll
    /// pulls in the whole framework closure. On hardware that alone held 131 assemblies twice
    /// (2026-10-14, against a 512 descriptor table).
    ///
    /// This resolver keeps Cecil's search behaviour and caching, and only changes where the
    /// bytes come from: <c>InMemory</c> copies a file into a MemoryStream and closes it, so a
    /// resolve costs memory that the cache can release, not a descriptor held until finalization.
    /// </summary>
    internal sealed class InMemoryAssemblyResolver : DefaultAssemblyResolver {

        /// <summary>
        /// The resolver reads the parameters of whoever asked for a resolution; flipping
        /// <c>InMemory</c> on them only changes where the module's bytes are read from (Cecil
        /// reads the whole file into a MemoryStream instead of keeping the file open), which is
        /// safe for a read and cannot change what is resolved.
        /// </summary>
        public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters) {
            parameters.InMemory = true;
            return base.Resolve(name, parameters);
        }
    }
}
