using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AnomalyRescueEvents
{
    /// <summary>
    /// Partner prefs must not run when partner is null.
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_RJW_Preferences_IsActive_NullPartner
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); } catch { continue; }
                foreach (Type t in types)
                {
                    if (t.Namespace == null || t.Namespace.IndexOf("rjw.Modules.Interactions", StringComparison.Ordinal) < 0)
                        continue;
                    foreach (MethodInfo mi in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                    {
                        if (mi.Name != "IsActive") continue;
                        ParameterInfo[] p = mi.GetParameters();
                        if (p.Length >= 2 && typeof(Pawn).IsAssignableFrom(p[0].ParameterType)
                            && typeof(Pawn).IsAssignableFrom(p[1].ParameterType))
                            yield return mi;
                    }
                }
            }
        }

        private static bool Prefix(Pawn partner, ref bool __result)
        {
            // Self-partnered solo is ok; only pure null is skipped.
            return true;
        }
    }

    /// <summary>
    /// Solo masturbation: set partner = self, then force a Masturbation_* interaction
    /// so SexBaseInitiator.Start and rimworld-animations have valid Sexprops.
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_ChooseInteraction_SoloMasturbation
    {
        private static MethodBase TargetMethod()
        {
            Type t = AccessTools.TypeByName("rjw.Modules.Interactions.SexInteractionHelper");
            return t == null ? null : AccessTools.Method(t, "ChooseInteraction");
        }

        private static bool Prefix(object props, ref bool __result)
        {
            if (props == null) return true;
            Type pt = props.GetType();
            FieldInfo partnerField = pt.GetField("partner");
            PropertyInfo partnerProp = pt.GetProperty("partner");
            Pawn partner = partnerField?.GetValue(props) as Pawn ?? partnerProp?.GetValue(props) as Pawn;
            FieldInfo pawnField = pt.GetField("pawn");
            PropertyInfo pawnProp = pt.GetProperty("pawn");
            Pawn pawn = pawnField?.GetValue(props) as Pawn ?? pawnProp?.GetValue(props) as Pawn;
            if (pawn == null) return true;

            // Solo: treat as self-partnered so body part lookups don't get null.
            if (partner == null)
            {
                if (partnerField != null) partnerField.SetValue(props, pawn);
                else if (partnerProp != null && partnerProp.CanWrite) partnerProp.SetValue(props, pawn);
                partner = pawn;
            }

            // Only intercept pure self-sex (masturbation path).
            if (partner != pawn) return true;

            string[] candidates = pawn.gender == Gender.Female
                ? new[] { "Masturbation_HandjobV", "Masturbation_HandjobA", "Masturbation_Breastjob", "Masturbation_HandjobP" }
                : new[] { "Masturbation_HandjobP", "Masturbation_AutoBreastjob", "Masturbation_HandjobV", "Masturbation_AutoFellatio" };

            InteractionDef idef = null;
            foreach (string name in candidates)
            {
                idef = DefDatabase<InteractionDef>.GetNamedSilentFail(name);
                if (idef != null) break;
            }
            if (idef == null)
            {
                idef = DefDatabase<InteractionDef>.AllDefsListForReading
                    .FirstOrDefault(d => d.defName != null && d.defName.StartsWith("Masturbation_", StringComparison.Ordinal));
            }
            if (idef == null) return true;

            try
            {
                Type sexInteractionType = AccessTools.TypeByName("rjw.Modules.Interactions.SexInteraction");
                object interaction = null;
                if (sexInteractionType != null)
                {
                    ConstructorInfo ctor = sexInteractionType.GetConstructor(new[] { typeof(InteractionDef) });
                    if (ctor != null) interaction = ctor.Invoke(new object[] { idef });
                }

                PropertyInfo interProp = pt.GetProperty("interaction");
                if (interProp != null && interaction != null)
                    interProp.SetValue(props, interaction);

                FieldInfo dictField = pt.GetField("dictionaryKey");
                if (dictField != null) dictField.SetValue(props, idef);

                __result = true;
                return false;
            }
            catch
            {
                return true;
            }
        }
    }

    /// <summary>
    /// rimworld-animations masturbation path:
    ///   Thing anchor = Bed ?? partner;  // both null for solo masturbation
    ///   StartGroupAnimation(..., null) creates ExtendedAnimatorAnchor_Thing(null)
    ///   → getDrawPos NRE, or our old guard returned Vector3.zero → sprites at map corner.
    /// Fix: redirect null-anchor starts to the no-anchor overload (play in place).
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_Anim_StartGroupAnimation_NullAnchor
    {
        private static MethodBase TargetMethod()
        {
            Type t = AccessTools.TypeByName("Rimworld_Animations.AnimationUtility");
            if (t == null) return null;
            // StartGroupAnimation(List&lt;Pawn&gt;, GroupAnimationDef, Thing)
            foreach (MethodInfo mi in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (mi.Name != "StartGroupAnimation") continue;
                ParameterInfo[] p = mi.GetParameters();
                if (p.Length == 3 && p[2].ParameterType == typeof(Thing))
                    return mi;
            }
            return null;
        }

        private static bool Prefix(object participants, object groupAnimationDef, Thing anchor)
        {
            if (anchor != null) return true; // normal partnered / bed sex

            // Solo masturbation: use the no-anchor overload so each pawn animates at their own DrawPos.
            Type util = AccessTools.TypeByName("Rimworld_Animations.AnimationUtility");
            MethodInfo noAnchor = null;
            foreach (MethodInfo mi in util.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (mi.Name != "StartGroupAnimation") continue;
                ParameterInfo[] p = mi.GetParameters();
                if (p.Length == 2) { noAnchor = mi; break; }
            }
            if (noAnchor == null) return true;
            try
            {
                noAnchor.Invoke(null, new object[] { participants, groupAnimationDef });
                Log.Message("[POL] Solo sex animation started in-place (null anchor redirected).");
            }
            catch (Exception ex)
            {
                Log.Warning("[POL] In-place animation start failed: " + ex.Message);
            }
            return false; // skip original null-anchor path
        }
    }

    /// <summary>
    /// Safety: if an anchor Thing was still null somehow, don't draw at (0,0).
    /// Fall back to not overriding DrawPos (leave original pawn position).
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_Anim_DrawPos_Guard
    {
        private static MethodBase TargetMethod()
        {
            Type t = AccessTools.TypeByName("Rimworld_Animations.ExtendedAnimatorAnchor_Thing");
            if (t == null) return null;
            return AccessTools.Method(t, "getDrawPos")
                ?? AccessTools.PropertyGetter(t, "DrawPos");
        }

        private static bool Prefix(object __instance, ref Vector3 __result)
        {
            FieldInfo f = AccessTools.Field(__instance.GetType(), "thing");
            Thing thing = f?.GetValue(__instance) as Thing;
            if (thing == null || !thing.Spawned)
            {
                // Signal callers: invalid anchor — CompExtendedAnimator should not IsAnchored with this.
                __result = new Vector3(float.NaN, 0f, float.NaN);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch]
    internal static class Patch_Anim_GetAnchor_Guard
    {
        private static MethodBase TargetMethod()
        {
            Type t = AccessTools.TypeByName("Rimworld_Animations.CompExtendedAnimator");
            if (t == null) return null;
            return AccessTools.Method(t, "getAnchor");
        }

        private static Exception Finalizer(Exception __exception, ref Vector3 __result)
        {
            if (__exception != null)
            {
                // NaN so DrawTracker postfix can detect invalid; better leave original DrawPos.
                __result = new Vector3(float.NaN, 0f, float.NaN);
                return null;
            }
            return null;
        }
    }

    [HarmonyPatch]
    internal static class Patch_Anim_IsAnchored_NullThing
    {
        private static MethodBase TargetMethod()
        {
            Type t = AccessTools.TypeByName("Rimworld_Animations.CompExtendedAnimator");
            if (t == null) return null;
            return AccessTools.PropertyGetter(t, "IsAnchored");
        }

        private static void Postfix(object __instance, ref bool __result)
        {
            if (!__result) return;
            FieldInfo anchorField = AccessTools.Field(__instance.GetType(), "anchor");
            object anchor = anchorField?.GetValue(__instance);
            if (anchor == null) { __result = false; return; }
            FieldInfo thingField = AccessTools.Field(anchor.GetType(), "thing");
            if (thingField != null)
            {
                Thing thing = thingField.GetValue(anchor) as Thing;
                if (thing == null || !thing.Spawned)
                    __result = false; // don't relocate DrawPos to garbage
            }
        }
    }

    [HarmonyPatch]
    internal static class Patch_FlightTracker_Notify_JobStarted_POLCarry
    {
        private static MethodBase TargetMethod()
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = asm.GetType("RimWorld.Pawn_FlightTracker");
                if (t == null) continue;
                MethodInfo mi = AccessTools.Method(t, "Notify_JobStarted", new[] { typeof(Job) })
                    ?? AccessTools.Method(t, "Notify_JobStarted");
                if (mi != null) return mi;
            }
            return null;
        }

        private static bool Prefix(Job job)
        {
            if (job?.def != null && job.def.defName == "POL_CarryReturn")
                return false;
            return true;
        }
    }
}
