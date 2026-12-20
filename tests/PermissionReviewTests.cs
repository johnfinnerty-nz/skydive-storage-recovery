using System.Security.AccessControl;
using System.Security.Principal;

namespace SkydiveRecovery;

internal static partial class Tests
{
    private static void TestPermissions()
    {
        const string current = "S-1-5-21-1-2-3-1001";
        const string extra = "S-1-5-21-1-2-3-1002";
        const string second = "S-1-5-21-1-2-3-1003";

        // Synthetic descriptors stay in memory. No name resolution or changes to on-disk ACLs.
        string[] Review(string rules)
        {
            var acl = new DirectorySecurity();
            acl.SetSecurityDescriptorSddlForm("D:" + rules, AccessControlSections.Access);
            var result = PermissionReview.Evaluate(acl, new SecurityIdentifier(current));
            Check(result.All(row => !row.Contains("S-1-") && !row.Contains('\\') && !row.Contains('/')));
            return result;
        }

        Test("permissions ignore standard principals and read-only entries", 1, _ =>
        {
            Check(Review($"(A;OICI;FA;;;{current})(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)" +
                $"(A;OICIID;0x001200A9;;;{extra})").Length == 0);
        });
        Test("permissions ignore Deny, inherit-only and ordinary Modify", 1, _ =>
        {
            Check(Review($"(D;OICI;FA;;;{second})(A;OICIIO;FA;;;{extra})" +
                $"(A;OICI;0x001301BF;;;{extra})").Length == 0);
        });
        Test("permissions flag explicit Modify plus Delete Child", 1, _ =>
        {
            var message = Review($"(A;OICI;0x001301FF;;;{extra})").Single();
            Check(message.Contains("Explicit") && message.Contains("Modify plus Delete Child") &&
                message.Contains("#69243"));
        });
        Test("permissions flag inherited Full Control once", 1, _ =>
        {
            var message = Review($"(A;OICIID;FA;;;{extra})").Single();
            Check(message.Contains("Inherited") && message.Contains("Full Control") &&
                message.Contains("#69306") && !message.Contains("#69243"));
        });
        Test("permissions count distinct identities and keep the strongest matching grant", 1, _ =>
        {
            var message = Review($"(A;OICI;0x001301FF;;;{extra})(A;OICIID;FA;;;{extra})" +
                $"(A;OICIID;FA;;;{second})").Single();
            Check(message.Contains("Inherited") && message.Contains("2 additional identities") &&
                message.Contains("#69306"));
        });
        Test("permissions retain both origins without double counting", 1, _ =>
        {
            var message = Review($"(A;OICI;FA;;;{extra})(A;OICIID;FA;;;{extra})").Single();
            Check(message.Contains("Explicit and inherited") && message.Contains("1 additional identity"));
        });
        Test("Delete Child alone does not imply Modify or Full Control", 1, _ =>
        {
            var message = Review($"(A;;0x40;;;{extra})").Single();
            Check(message.Contains("Delete Child") && !message.Contains("Modify") &&
                !message.Contains("Full Control"));
        });
    }
}
