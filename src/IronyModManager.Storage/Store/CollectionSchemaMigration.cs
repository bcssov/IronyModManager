using System;
using IronyModManager.Shared;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using IronyModManager.Models.Common;
using Newtonsoft.Json.Linq;

namespace IronyModManager.Storage.Store;

/// <summary>Convert the old wire shape before domain model population. Keep unrelated items intact.</summary>
internal sealed class CollectionSchemaMigration
{
    private readonly (string Old, string Current, MemberFields Bit)[] fields =
    [
        ("Mods", "Descriptor", MemberFields.Descriptor), ("ModNames", "Name", MemberFields.Name),
        ("ModPaths", "Path", MemberFields.Path), ("ModIds", "Source", MemberFields.Source)
    ];

    public void Prepare(JArray items, bool legacy, bool enroll = false, Shared.Configuration.EnrolledCollection[] identities = null)
    {
        var index = 0;
        // StoreConverter consumes the envelope positionally. Canonicalize by key first.
        foreach (var item in items)
        {
            if (item is not JObject entry || entry["Type"]?.Type != JTokenType.String ||
                entry["Name"]?.Type != JTokenType.String || entry["Value"] == null || entry.Count != 3)
                throw new InvalidDataException("Invalid profile entry.");
            var label = entry["Name"];
            entry.Remove("Name");
            var value = entry["Value"];
            entry.Remove("Value");
            entry.Add("Name", label);
            entry.Add("Value", value);
            if ((string)entry["Name"] != "ModCollection") continue;
            if ((string)entry["Type"] is not ("IEnumerable<IronyModManager.Models.ModCollection>" or
                "IEnumerable<IronyModManager.Models.Common.IModCollection>"))
                throw new InvalidDataException("Unsupported collection type.");
            if (item["Value"] is not JArray rows) throw new InvalidDataException("Invalid collections.");
            foreach (var token in rows)
            {
                if (token is not JObject row) throw new InvalidDataException("Invalid collection.");
                if (legacy)
                {
                    if (row["CollectionId"] != null || row["PatchDirectoryName"] != null || row["Members"] != null)
                        throw new InvalidDataException("Mixed collection schemas.");
                    var members = new JArray();
                    foreach (var (old, current, bit) in fields)
                    {
                        if (row[old] == null) continue;
                        if (row[old].Type == JTokenType.Null && old != "Mods")
                        {
                            row.Remove(old);
                            continue;
                        }
                        if (row[old] is not JArray values) throw new InvalidDataException("Invalid historical column.");
                        for (var i = 0; i < values.Count; i++)
                        {
                            if (members.Count == i) members.Add(new JObject { ["Fields"] = 0 });
                            var slot = members[i]!;
                            slot["Fields"] = (int)slot["Fields"]! | (int)bit;
                            slot[current] = values[i];
                        }
                        row.Remove(old);
                    }
                    row["Members"] = members;
                    row["CollectionId"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    row["PatchDirectoryName"] = CollectionPatch.Legacy((string)row["Name"]);
                }
                if (enroll)
                {
                    if (row["OwnershipId"] != null || row["OwnershipRoot"] != null)
                        throw new InvalidDataException("Mixed ownership epochs.");
                    var reviewed = identities == null ? null : identities[index];
                    if (reviewed != null && !legacy && (string)row["CollectionId"] != reviewed.CollectionId)
                        throw new InvalidDataException("Changed collection identity.");
                    if (reviewed != null) row["CollectionId"] = reviewed.CollectionId;
                    row["OwnershipId"] = (reviewed?.OwnershipId ?? SequentialGuidGenerator.Shared.Next()).ToString("D");
                    row["OwnershipRoot"] = reviewed?.OwnershipRoot;
                    index++;
                }
                if (!Guid.TryParseExact((string)row["OwnershipId"], "D", out var owner) || owner == Guid.Empty)
                    throw new InvalidDataException("Missing ownership identity.");
                if (row["Members"] is not JArray slots || row["CollectionId"]?.Type != JTokenType.String ||
                    row["PatchDirectoryName"]?.Type != JTokenType.String ||
                    fields.Any(f => row.GetValue(f.Old, StringComparison.OrdinalIgnoreCase) != null))
                    throw new InvalidDataException("Incomplete collection identity.");
                foreach (var slot in slots)
                {
                    if (slot["Fields"]?.Type != JTokenType.Integer) throw new InvalidDataException("Missing member flags.");
                    foreach (var (_, current, bit) in fields)
                        if (((int)slot["Fields"]! & (int)bit) != 0 && slot[current] == null)
                            throw new InvalidDataException("Missing member value.");
                }
            }
        }
        if (identities != null && index != identities.Length) throw new InvalidDataException("Changed collection count.");
    }
}
