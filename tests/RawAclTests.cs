using System.Security.AccessControl;
using System.Security.Principal;

namespace SkydiveRecovery;

internal static partial class Tests
{
    private static void TestRawAcls()
    {
        var user = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        var other = new SecurityIdentifier("S-1-5-21-1-2-3-1002");
        const int rights = (int)FileSystemRights.FullControl;
        const AceFlags children = AceFlags.ContainerInherit | AceFlags.ObjectInherit;
        const ControlFlags present = ControlFlags.DiscretionaryAclPresent;

        byte[] Encode(RawAcl? acl, ControlFlags flags = present)
        {
            var descriptor = new RawSecurityDescriptor(flags, user, null, null, acl);
            var bytes = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(bytes, 0);
            return bytes;
        }

        // Keep the first entry valid so an unsupported second entry cannot be overlooked.
        byte[] Pair(GenericAce second)
        {
            var revision = second is ObjectAce ? GenericAcl.AclRevisionDS : GenericAcl.AclRevision;
            var acl = new RawAcl(revision, 2);
            acl.InsertAce(0, new CommonAce(children, AceQualifier.AccessAllowed, rights, user, false, null));
            acl.InsertAce(1, second);
            return Encode(acl);
        }

        Test("raw access permits matching plain and inherited Allow entries", 1, _ =>
        {
            var bytes = Pair(new CommonAce(children | AceFlags.Inherited, AceQualifier.AccessAllowed,
                rights, other, false, null));
            var original = bytes.ToArray();
            InheritedSetup.ValidateRules(bytes, 2);
            Check(bytes.SequenceEqual(original));
            Refuses(() => InheritedSetup.ValidateRules(bytes, 1));
            Refuses(() => InheritedSetup.ValidateRules(bytes, 3));
        });

        foreach (var (label, bytes) in new[]
        {
            ("absent", Encode(null, ControlFlags.None)),
            ("null", Encode(null)),
            ("empty", Encode(new RawAcl(GenericAcl.AclRevision, 0)))
        })
            Test($"raw access rejects {label} DACL", 1, _ =>
                Refuses(() => InheritedSetup.ValidateRules(bytes, 0)));

        var unsupported = new (string Label, GenericAce Entry)[]
        {
            ("Deny", new CommonAce(children, AceQualifier.AccessDenied, rights, other, false, null)),
            ("callback without payload", new CommonAce(children, AceQualifier.AccessAllowed,
                rights, other, true, null)),
            ("callback with payload", new CommonAce(children, AceQualifier.AccessAllowed,
                rights, other, true, new byte[] { 1, 2, 3, 4 })),
            ("opaque plain Allow", new CommonAce(children, AceQualifier.AccessAllowed,
                rights, other, false, new byte[] { 1, 2, 3, 4 })),
            ("object-specific Allow", new ObjectAce(children, AceQualifier.AccessAllowed,
                rights, other, ObjectAceFlags.ObjectAceTypePresent, Guid.NewGuid(), Guid.Empty, false, null))
        };
        foreach (var (label, entry) in unsupported)
            Test($"raw access rejects {label} even when rule counts match", 1, _ =>
            {
                byte[] bytes = Pair(entry);
                Refuses(() => InheritedSetup.ValidateRules(bytes, 2));
            });
    }
}
