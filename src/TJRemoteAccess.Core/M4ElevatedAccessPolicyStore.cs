// SPDX-License-Identifier: GPL-2.0-or-later
// Read-only policy staging diagnostics. No file is created by the service and
// a valid staged policy is NOT permission to launch a privileged worker.
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace TJ.RemoteAccess.M4;

internal enum ElevatedPolicyState { Disabled, Rejected, StagedNotActive }

internal static class ElevatedAccessPolicyStore
{
    internal const string FileName = "elevated-access-policy.json";
    private const int MaxPolicyBytes = 4096;
    private static readonly HashSet<string> Fields = new(StringComparer.Ordinal)
    {
        "SchemaVersion", "Enabled", "Mode", "HostCertificateSha256",
        "ControllerCertificateSha256", "OwnerSid", "LeaseSeconds"
    };

    internal static ElevatedAccessPolicy? Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is <= 0 or > MaxPolicyBytes) return null;
        if (bytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) bytes = bytes[3..];
        try
        {
            using var document = JsonDocument.Parse(bytes.ToArray(),
                new JsonDocumentOptions { MaxDepth = 3 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!Fields.Contains(property.Name) || !seen.Add(property.Name)) return null;
            if (seen.Count != Fields.Count) return null;
            var policy = document.RootElement.Deserialize<ElevatedAccessPolicy>();
            return policy is { IsValid: true } ? policy : null;
        }
        catch (JsonException) { return null; }
    }

    // Only this fixed Program Files location is supported. A developer build
    // or a relocated service is deliberately unable to stage elevated policy.
    // This is a conservative preflight, not a handle-bound proof for a future
    // privileged worker. A real worker still needs its own security review.
    internal static (ElevatedPolicyState State, ElevatedAccessPolicy? Policy) ReadStagedPolicy()
    {
        if (!OperatingSystem.IsWindows()) return (ElevatedPolicyState.Rejected, null);
        try
        {
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (string.IsNullOrWhiteSpace(programFiles))
                return (ElevatedPolicyState.Rejected, null);
            string parent = Path.Combine(programFiles, "TJ.RemoteAccess");
            string install = Path.Combine(parent, "ServicePreview");
            if (!string.Equals(Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(install), StringComparison.OrdinalIgnoreCase))
                return (ElevatedPolicyState.Rejected, null);
            string path = Path.Combine(install, FileName);
            if (!File.Exists(path)) return (ElevatedPolicyState.Disabled, null);
            foreach (string folder in new[] { programFiles, parent, install })
            {
                var info = new DirectoryInfo(folder);
                if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    !ProtectedDescriptor(info.GetAccessControl(AccessControlSections.Access |
                        AccessControlSections.Owner).GetSecurityDescriptorBinaryForm()))
                    return (ElevatedPolicyState.Rejected, null);
            }
            var file = new FileInfo(path);
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                !ProtectedDescriptor(file.GetAccessControl(AccessControlSections.Access |
                    AccessControlSections.Owner).GetSecurityDescriptorBinaryForm()))
                return (ElevatedPolicyState.Rejected, null);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > MaxPolicyBytes)
                return (ElevatedPolicyState.Rejected, null);
            byte[] bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) return (ElevatedPolicyState.Rejected, null);
            var policy = Parse(bytes);
            return policy is null ? (ElevatedPolicyState.Rejected, null)
                : (ElevatedPolicyState.StagedNotActive, policy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or System.Security.SecurityException or
            NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return (ElevatedPolicyState.Rejected, null);
        }
    }

    // Reject any unknown or conditional DACL ACE, NULL DACL and nonprivileged
    // write/delete/change-owner rights. Check actual objects, not localized
    // account names or the existence of a Program Files prefix alone.
    internal static bool ProtectedDescriptor(byte[] descriptor)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var sd = new RawSecurityDescriptor(descriptor, 0);
            if (sd.Owner is null || !TrustedSid(sd.Owner.Value) || sd.DiscretionaryAcl is null)
                return false;
            const int dangerous = 0x500D0156;
            foreach (GenericAce raw in sd.DiscretionaryAcl)
            {
                if (raw is not CommonAce ace || ace.IsCallback ||
                    ace.AceQualifier is not (AceQualifier.AccessAllowed or AceQualifier.AccessDenied))
                    return false;
                if ((ace.AceFlags & AceFlags.InheritOnly) != 0 ||
                    ace.AceQualifier == AceQualifier.AccessDenied)
                    continue;
                if ((ace.AccessMask & dangerous) != 0 && !TrustedSid(ace.SecurityIdentifier.Value))
                    return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        { return false; }
    }

    private static bool TrustedSid(string sid) => sid is
        "S-1-5-18" or "S-1-5-32-544" or
        "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"; // TrustedInstaller
}
