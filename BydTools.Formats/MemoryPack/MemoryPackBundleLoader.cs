using MessagePack;

namespace BydTools.Formats.MemoryPack;

/// <summary>
/// Loads a single-file <c>schema-bundle.{msgpack.lz4,json}</c> (<c>beyond-mp-bundle/1</c>)
/// emitted by <c>beyond-schema-dumper</c> directly into <see cref="MemoryPackSchema"/> and union maps.
/// </summary>
internal static class MemoryPackBundleLoader
{
    public const string ExpectedFormat = "beyond-mp-bundle/1";

    public static (MemoryPackSchema Schema, IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>> UnionMaps) Load(
        string bundlePath)
    {
        if (!File.Exists(bundlePath))
            throw new FileNotFoundException("schema-bundle.msgpack.lz4 / schema-bundle.json was not found.", bundlePath);

        return LoadFromBytes(File.ReadAllBytes(bundlePath));
    }

    public static (MemoryPackSchema Schema, IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>> UnionMaps) LoadFromBytes(
        ReadOnlyMemory<byte> bundleData) =>
        SchemaFile.Parse(bundleData, ReadBundleMsgPack);

    private static (MemoryPackSchema, IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>>) ReadBundleMsgPack(
        ref MessagePackReader reader)
    {
        if (reader.NextMessagePackType != MessagePackType.Map)
            throw new InvalidDataException("schema-bundle is not a map.");

        string? format = null;
        int schemaVersion = 0;
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        var byBasename = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var markers = new HashSet<string>(StringComparer.Ordinal);
        var enumWidths = new Dictionary<string, byte>(StringComparer.Ordinal);
        var unmanaged = new Dictionary<string, MpUnmanagedLayout>(StringComparer.Ordinal);
        var unions = new Dictionary<string, IReadOnlyDictionary<int, string>>(StringComparer.Ordinal);
        MpRootRules? rootRules = null;
        var rawTypes = new List<RawBundleType>();

        int rootCount = reader.ReadMapHeader();
        for (int i = 0; i < rootCount; i++)
        {
            if (!SchemaFile.TryReadKeySpan(ref reader, out var key))
            {
                reader.Skip();
                continue;
            }

            if (key.SequenceEqual("format"u8))
                format = SchemaFile.ReadNullableString(ref reader);
            else if (key.SequenceEqual("schema_version"u8))
                SchemaFile.TryReadInt32(ref reader, out schemaVersion);
            else if (key.SequenceEqual("kinds"u8))
                ReadStringMap(ref reader, kinds);
            else if (key.SequenceEqual("by_basename"u8))
                ReadBasenameMap(ref reader, byBasename);
            else if (key.SequenceEqual("root_rules"u8))
                rootRules = ReadRootRules(ref reader);
            else if (key.SequenceEqual("enums"u8))
                ReadEnumsMap(ref reader, enumWidths);
            else if (key.SequenceEqual("unmanaged"u8))
                MemoryPackSchemaLoader.ApplyUnmanagedMsgPack(ref reader, unmanaged);
            else if (key.SequenceEqual("unions"u8))
                ReadUnionsMap(ref reader, unions);
            else if (key.SequenceEqual("types"u8))
                ReadRawTypes(ref reader, rawTypes);
            else
                reader.Skip();
        }

        if (format != ExpectedFormat || schemaVersion != 1)
        {
            throw new InvalidDataException(
                $"Unsupported schema-bundle format \"{format ?? "(missing)"}\" version {schemaVersion} "
                + $"(expected \"{ExpectedFormat}\" v1).");
        }

        var byTarget = new Dictionary<string, List<MpType>>(StringComparer.Ordinal);
        var byWrapper = new Dictionary<string, MpType>(StringComparer.Ordinal);
        foreach (RawBundleType raw in rawTypes)
        {
            if (raw.SerializeMarker)
                markers.Add(raw.TargetType);

            MpMember[] wire = FinalizeMembers(raw.Wire, kinds);
            MpMember[]? mpWire = raw.MemorypackWire != null ? FinalizeMembers(raw.MemorypackWire, kinds) : null;
            MemoryPackSchemaLoader.AddWrapper(byTarget, byWrapper, new MpType
            {
                TargetType = raw.TargetType,
                WrapperType = raw.WrapperType,
                HasDeserialize = raw.HasDeserialize,
                Wire = wire,
                SerializeMarker = raw.SerializeMarker,
                ParentType = raw.ParentType,
                UnionKey = raw.UnionKey,
                MemorypackWire = mpWire,
            });
        }

        var schema = new MemoryPackSchema(byTarget, byWrapper, byBasename, kinds, markers, enumWidths, unmanaged, rootRules);
        return (schema, unions);
    }

    private static MpRootRules? ReadRootRules(ref MessagePackReader reader)
    {
        if (reader.NextMessagePackType != MessagePackType.Map)
        {
            reader.Skip();
            return null;
        }

        var exactPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pathPatterns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dirPrefixes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var basenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int count = reader.ReadMapHeader();
        for (int i = 0; i < count; i++)
        {
            if (!SchemaFile.TryReadKeySpan(ref reader, out var key))
            {
                reader.Skip();
                continue;
            }

            if (key.SequenceEqual("exact_paths"u8))
                ReadStringMap(ref reader, exactPaths);
            else if (key.SequenceEqual("path_patterns"u8))
                ReadStringMap(ref reader, pathPatterns);
            else if (key.SequenceEqual("dir_prefixes"u8))
                ReadStringMap(ref reader, dirPrefixes);
            else if (key.SequenceEqual("basenames"u8))
                ReadStringMap(ref reader, basenames);
            else
                reader.Skip();
        }

        var rules = new MpRootRules(exactPaths, dirPrefixes, basenames, pathPatterns);
        return rules.IsEmpty ? null : rules;
    }

    private static MpMember[] FinalizeMembers(RawBundleMember[] rawMembers, Dictionary<string, string> kinds)
    {
        var members = new MpMember[rawMembers.Length];
        for (int i = 0; i < rawMembers.Length; i++)
        {
            RawBundleMember m = rawMembers[i];
            members[i] = new MpMember
            {
                Name = m.Name,
                Type = m.Type,
                Kind = MemoryPackSchema.Classify(m.Type, kinds),
                CollectionEncoding = MpCollectionEncodingParser.Parse(m.CollectionEncoding),
                PairMidPad = m.PairMidPad,
                PairEndPad = m.PairEndPad,
            };
        }

        return members;
    }

    private static void ReadStringMap(ref MessagePackReader reader, Dictionary<string, string> dest)
    {
        if (reader.NextMessagePackType != MessagePackType.Map)
        {
            reader.Skip();
            return;
        }

        int count = reader.ReadMapHeader();
        for (int i = 0; i < count; i++)
        {
            string? k = SchemaFile.ReadNullableString(ref reader);
            string? v = SchemaFile.ReadNullableString(ref reader);
            if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v))
                dest[k] = v;
        }
    }

    private static void ReadBasenameMap(ref MessagePackReader reader, Dictionary<string, List<string>> dest)
    {
        if (reader.NextMessagePackType != MessagePackType.Map)
        {
            reader.Skip();
            return;
        }

        int count = reader.ReadMapHeader();
        for (int i = 0; i < count; i++)
        {
            string? basename = SchemaFile.ReadNullableString(ref reader);
            if (basename == null || reader.NextMessagePackType != MessagePackType.Array)
            {
                reader.Skip();
                continue;
            }

            int n = reader.ReadArrayHeader();
            var list = new List<string>(n);
            for (int j = 0; j < n; j++)
            {
                string? item = SchemaFile.ReadNullableString(ref reader);
                if (!string.IsNullOrEmpty(item))
                    list.Add(item);
            }

            dest[basename] = list;
        }
    }

    private static void ReadEnumsMap(ref MessagePackReader reader, Dictionary<string, byte> enumWidths)
    {
        if (reader.NextMessagePackType != MessagePackType.Map)
        {
            reader.Skip();
            return;
        }

        int count = reader.ReadMapHeader();
        for (int i = 0; i < count; i++)
        {
            string? name = SchemaFile.ReadNullableString(ref reader);
            if (SchemaFile.TryReadInt32(ref reader, out int w))
                MemoryPackSchemaLoader.AddEnumWidth(enumWidths, name, w);
        }
    }

    private static void ReadUnionsMap(
        ref MessagePackReader reader,
        Dictionary<string, IReadOnlyDictionary<int, string>> unions)
    {
        if (reader.NextMessagePackType != MessagePackType.Map)
        {
            reader.Skip();
            return;
        }

        int count = reader.ReadMapHeader();
        for (int i = 0; i < count; i++)
        {
            string? key = SchemaFile.ReadNullableString(ref reader);
            if (key == null || reader.NextMessagePackType != MessagePackType.Map)
            {
                reader.Skip();
                continue;
            }

            int tagCount = reader.ReadMapHeader();
            var map = new Dictionary<int, string>(tagCount);
            for (int j = 0; j < tagCount; j++)
            {
                string? tagStr = SchemaFile.ReadNullableString(ref reader);
                string? target = SchemaFile.ReadNullableString(ref reader);
                if (tagStr != null && int.TryParse(tagStr, out int tag) && !string.IsNullOrWhiteSpace(target))
                    map[tag] = target;
            }

            unions[key] = map;
        }
    }

    private static void ReadRawTypes(ref MessagePackReader reader, List<RawBundleType> dest)
    {
        if (reader.NextMessagePackType != MessagePackType.Array)
        {
            reader.Skip();
            return;
        }

        int count = reader.ReadArrayHeader();
        dest.EnsureCapacity(count);
        for (int i = 0; i < count; i++)
        {
            if (reader.NextMessagePackType != MessagePackType.Map)
            {
                reader.Skip();
                continue;
            }

            string? wrapperType = null;
            string? targetType = null;
            string? parentType = null;
            string? unionKey = null;
            bool hasDeserialize = false;
            bool serializeMarker = false;
            RawBundleMember[] wire = [];
            RawBundleMember[]? mpWire = null;

            int props = reader.ReadMapHeader();
            for (int p = 0; p < props; p++)
            {
                if (!SchemaFile.TryReadKeySpan(ref reader, out var prop))
                {
                    reader.Skip();
                    continue;
                }

                if (prop.SequenceEqual("wrapper_type"u8))
                    wrapperType = SchemaFile.ReadNullableString(ref reader);
                else if (prop.SequenceEqual("target_type"u8))
                    targetType = SchemaFile.ReadNullableString(ref reader);
                else if (prop.SequenceEqual("parent_type"u8))
                    parentType = SchemaFile.ReadNullableString(ref reader);
                else if (prop.SequenceEqual("union_key"u8))
                    unionKey = SchemaFile.ReadNullableString(ref reader);
                else if (prop.SequenceEqual("has_deserialize"u8))
                    hasDeserialize = SchemaFile.ReadBoolOrSkip(ref reader);
                else if (prop.SequenceEqual("serialize_marker"u8))
                    serializeMarker = SchemaFile.ReadBoolOrSkip(ref reader);
                else if (prop.SequenceEqual("wire"u8))
                    wire = ReadRawMembers(ref reader);
                else if (prop.SequenceEqual("memorypack_wire"u8))
                {
                    RawBundleMember[] mp = ReadRawMembers(ref reader);
                    if (mp.Length > 0)
                        mpWire = mp;
                }
                else
                    reader.Skip();
            }

            if (wrapperType == null || targetType == null)
                continue;

            dest.Add(new RawBundleType(
                wrapperType,
                targetType,
                parentType,
                unionKey,
                hasDeserialize,
                serializeMarker,
                wire,
                mpWire));
        }
    }

    private static RawBundleMember[] ReadRawMembers(ref MessagePackReader reader)
    {
        if (reader.NextMessagePackType != MessagePackType.Array)
        {
            reader.Skip();
            return [];
        }

        int count = reader.ReadArrayHeader();
        var list = new List<RawBundleMember>(count);
        for (int i = 0; i < count; i++)
        {
            if (reader.NextMessagePackType != MessagePackType.Map)
            {
                reader.Skip();
                continue;
            }

            string? name = null;
            string? type = null;
            string? encoding = null;
            int? midPad = null;
            int? endPad = null;
            int props = reader.ReadMapHeader();
            for (int p = 0; p < props; p++)
            {
                if (!SchemaFile.TryReadKeySpan(ref reader, out var prop))
                {
                    reader.Skip();
                    continue;
                }

                if (prop.SequenceEqual("name"u8))
                    name = SchemaFile.ReadNullableString(ref reader);
                else if (prop.SequenceEqual("type"u8))
                    type = SchemaFile.ReadNullableString(ref reader);
                else if (prop.SequenceEqual("collection_encoding"u8))
                    encoding = SchemaFile.ReadNullableString(ref reader);
                else if (prop.SequenceEqual("pair_mid_pad"u8) && SchemaFile.TryReadInt32(ref reader, out int mp))
                    midPad = mp;
                else if (prop.SequenceEqual("pair_end_pad"u8) && SchemaFile.TryReadInt32(ref reader, out int ep))
                    endPad = ep;
                else if (!prop.SequenceEqual("pair_mid_pad"u8) && !prop.SequenceEqual("pair_end_pad"u8))
                    reader.Skip();
            }

            if (name != null && type != null)
                list.Add(new RawBundleMember(name, type, encoding, midPad, endPad));
        }

        return [.. list];
    }

    private sealed record RawBundleType(
        string WrapperType,
        string TargetType,
        string? ParentType,
        string? UnionKey,
        bool HasDeserialize,
        bool SerializeMarker,
        RawBundleMember[] Wire,
        RawBundleMember[]? MemorypackWire);

    private sealed record RawBundleMember(
        string Name,
        string Type,
        string? CollectionEncoding,
        int? PairMidPad,
        int? PairEndPad);
}
