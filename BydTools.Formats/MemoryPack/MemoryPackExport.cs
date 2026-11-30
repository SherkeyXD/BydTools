namespace BydTools.Formats.MemoryPack;

/// <summary>
/// Layout of a beyond-mp-schema export directory or single-file runtime bundle.
/// Supports <c>schema-bundle.{msgpack.lz4,json}</c> (preferred) as well as the legacy
/// 5-file stems (<c>schemas</c>, <c>type_index</c>, <c>union-map</c>, <c>enums</c>, <c>unmanaged</c>).
/// </summary>
public static class MemoryPackExport
{
    public const string BundleStem = "schema-bundle";
    public const string SchemasStem = "schemas";
    public const string TypeIndexStem = "type_index";
    public const string UnionMapStem = "union-map";
    public const string EnumsStem = "enums";
    public const string UnmanagedStem = "unmanaged";

    public const string SchemasFileName = "schemas.json";
    public const string TypeIndexFileName = "type_index.json";

    public readonly record struct Paths(string Schema, string TypeIndex, string? UnionMap, string? Bundle = null)
    {
        public bool HasBundle => !string.IsNullOrWhiteSpace(Bundle);
    }

    /// <summary>
    /// Resolves schema files from an export directory or a direct <c>schema-bundle</c> file path.
    /// Prefers <c>schema-bundle.{msgpack.lz4,json}</c> when present.
    /// </summary>
    public static Paths Resolve(string schemaDirOrBundle)
    {
        if (string.IsNullOrWhiteSpace(schemaDirOrBundle))
            throw new ArgumentException("Schema path cannot be empty.", nameof(schemaDirOrBundle));

        string fullPath = Path.GetFullPath(schemaDirOrBundle);
        if (File.Exists(fullPath))
            return new Paths(string.Empty, string.Empty, null, fullPath);

        if (SchemaFile.Find(fullPath, BundleStem) is string bundlePath)
            return new Paths(string.Empty, string.Empty, null, Path.GetFullPath(bundlePath));

        string schema = SchemaFile.Find(fullPath, SchemasStem)
            ?? Path.Combine(fullPath, SchemasFileName);
        string index = SchemaFile.Find(fullPath, TypeIndexStem)
            ?? Path.Combine(fullPath, TypeIndexFileName);
        string? unionMap = SchemaFile.Find(fullPath, UnionMapStem);
        return new Paths(
            Path.GetFullPath(schema),
            Path.GetFullPath(index),
            string.IsNullOrWhiteSpace(unionMap) ? null : Path.GetFullPath(unionMap),
            null
        );
    }

    /// <summary>
    /// Loads a <see cref="MemoryPackSchema"/> and union map from either a single-file
    /// <c>schema-bundle</c> or a legacy multi-file export directory.
    /// </summary>
    public static (MemoryPackSchema Schema, IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>> UnionMaps) Load(
        string schemaDirOrBundle,
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>>? fallbackUnionMaps = null)
    {
        Paths paths = Resolve(schemaDirOrBundle);
        if (paths.HasBundle)
            return MemoryPackBundleLoader.Load(paths.Bundle!);

        MemoryPackSchema schema = MemoryPackSchema.Load(paths.Schema, paths.TypeIndex);
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>> unions = string.IsNullOrWhiteSpace(paths.UnionMap)
            ? fallbackUnionMaps ?? new Dictionary<string, IReadOnlyDictionary<int, string>>(StringComparer.Ordinal)
            : JsonDataMemoryPack.LoadUnionMap(paths.UnionMap);
        return (schema, unions);
    }
}
