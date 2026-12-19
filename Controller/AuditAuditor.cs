using System;
using System.Collections.Generic;
using System.Linq;

namespace FullHWIDTempEngine
{
    public static class AuditAuditor
    {
        public static List<AuditEntry> Diff(List<AuditEntry> before, List<AuditEntry> after)
        {
            var result = new List<AuditEntry>();
            var afterLookup = after.ToDictionary(a => $"{a.Category}|{a.Field}", a => a);

            foreach (var b in before)
            {
                var key = $"{b.Category}|{b.Field}";
                if (afterLookup.TryGetValue(key, out var a))
                {
                    bool changed = !string.Equals(b.Before, a.After, StringComparison.OrdinalIgnoreCase);
                    result.Add(new AuditEntry
                    {
                        Category = b.Category,
                        Field = b.Field,
                        Before = b.Before,
                        After = a.After,
                        Status = changed ? "VERIFIED_CHANGED" : "VERIFIED_UNCHANGED",
                        Detail = a.Detail
                    });
                }
                else
                {
                    result.Add(new AuditEntry
                    {
                        Category = b.Category,
                        Field = b.Field,
                        Before = b.Before,
                        After = "(not re-read)",
                        Status = "SKIPPED",
                        Detail = "After snapshot missing for this field"
                    });
                }
            }
            return result;
        }

        public static int CountStatus(List<AuditEntry> audit, string status)
        {
            return audit.Count(a => string.Equals(a.Status, status, StringComparison.OrdinalIgnoreCase));
        }

        public static string Summary(List<AuditEntry> audit)
        {
            var applied = CountStatus(audit, "APPLIED");
            var verified = CountStatus(audit, "VERIFIED_CHANGED");
            var skipped = CountStatus(audit, "SKIPPED");
            var requiresRing0 = CountStatus(audit, "REQUIRES_RING0");
            var requiresTool = CountStatus(audit, "REQUIRES_TOOL");
            var errors = CountStatus(audit, "ERROR");
            return $"Applied={applied} VerifiedChanged={verified} Skipped={skipped} RequiresRing0={requiresRing0} RequiresTool={requiresTool} Errors={errors}";
        }
    }
}
