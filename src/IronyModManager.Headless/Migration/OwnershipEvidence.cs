using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using IronyModManager.IO.Common;
using IronyModManager.Shared.Configuration;

namespace IronyModManager.Headless.Migration;

internal sealed record EnrollmentRow(string Game, string Leaf, string Id, Guid Owner, string Data, string Custom);
internal sealed partial record OwnershipPlan(Guid Transaction, string SourceKind, string SourceDigest, string ParentId,
    EnrollmentRow[] Rows, PhysicalRoot[] Roots, OwnershipSlot[] Slots)
{
    internal string Digest => Hash(JsonSerializer.SerializeToUtf8Bytes(this));
    internal MigrationReceipt Receipt => new(1, Transaction, SourceKind, SourceDigest, Digest);
    internal EnrolledCollection[] Identities => Rows.Select(row => new EnrolledCollection(row.Id, row.Owner,
        Slots.SingleOrDefault(slot => slot.Owner == row.Owner)?.Root.Id)).ToArray();
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
