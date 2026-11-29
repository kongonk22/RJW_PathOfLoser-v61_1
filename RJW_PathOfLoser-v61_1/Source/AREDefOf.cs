using RimWorld;
using Verse;

namespace AnomalyRescueEvents
{
    [DefOf]
    public static class AREDefOf
    {
        public static JobDef ARE_CapturePawn;
        public static JobDef ARE_GuestStay;
        static AREDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(AREDefOf));
    }
}
