using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace RaidersNeverDie;

[HarmonyPatch(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.CheckForStateChange))]
public static class Pawn_HealthTracker_CheckForStateChange
{
    public static bool Prefix(Pawn_HealthTracker __instance, DamageInfo? dinfo, Hediff hediff, Pawn ___pawn,
        out bool __state)
    {
        // Tells the postfix whether vanilla would reach its final crawl check
        __state = false;

        // Vanilla 1.7 also skips pawns that are being killed
        if (__instance.Dead || __instance.isBeingKilled)
        {
            return false;
        }

        if (ModsConfig.BiotechActive && ___pawn.mechanitor != null)
        {
            ___pawn.mechanitor.Notify_HediffStateChange(hediff);
        }

        if (hediff != null && hediff.def.blocksSleeping && !___pawn.Awake())
        {
            return true;
        }

        // Vanilla 1.7 refreshes work types when a hediff disables work tags
        if (hediff?.CurStage != null && hediff.CurStage.disabledWorkTags != WorkTags.None)
        {
            ___pawn.Notify_DisabledWorkTypesChanged();
        }

        // Let vanilla end the job of a pawn that can no longer crawl
        if (___pawn.Crawling && !__instance.CanCrawl && ___pawn.CurJob != null)
        {
            return true;
        }

        if (__instance.ShouldBeDead())
        {
            return true;
        }

        __state = true;
        if (!__instance.Downed)
        {
            if (__instance.ShouldBeDowned())
            {
                // Vanilla returns before the crawl check after killing or downing a pawn
                __state = false;

                // Let vanilla handle pawns with a set death chance: forced deaths (Odyssey drones),
                // pawn and kind overrides, mutants and entities
                if (___pawn.kindDef.forceDeathOnDowned || __instance.overrideDeathOnDownedChance >= 0f ||
                    ___pawn.IsMutant && ___pawn.mutant.Def.deathOnDownedChance >= 0f ||
                    ___pawn.kindDef.overrideDeathOnDownedChance.HasValue ||
                    ModsConfig.AnomalyActive && ___pawn.Faction == Faction.OfEntities && ___pawn.MapHeld != null)
                {
                    return true;
                }

                // Vanilla 1.7 also rolls for capacity-loss hediffs and skips deactivated pawns
                if (!__instance.forceDowned &&
                    (dinfo.HasValue && dinfo.Value.Def.ExternalViolenceFor(___pawn) ||
                     hediff != null && hediff.def.canApplyDodChanceForCapacityChanges) &&
                    !___pawn.IsWildMan() && !___pawn.IsDeactivated() && ___pawn.Faction is not { IsPlayer: true } &&
                    ___pawn.HostFaction is not { IsPlayer: true })
                {
                    // Vanilla 1.7 also counts hediffs that prevent death
                    var deathless = ModsConfig.BiotechActive &&
                                    ___pawn.genes?.HasActiveGene(GeneDefOf.Deathless) == true ||
                                    __instance.hediffSet.HasPreventsDeath;
                    var animalChance = RNDSettings.AnimalDeaths * 0.5f;
                    var raiderChance = RNDSettings.RaiderDeaths *
                                       ((Find.Storyteller.difficulty.unwaveringPrisoners
                                            ? HealthTuning
                                                .DeathOnDownedChance_NonColonyHumanlikeFromPopulationIntentCurve
                                            : HealthTuning
                                                .DeathOnDownedChance_NonColonyHumanlikeFromPopulationIntentCurve_WaveringPrisoners)
                                        .Evaluate(StorytellerUtilityPopulation.PopulationIntent) *
                                        Find.Storyteller.difficulty.enemyDeathOnDownedChanceFactor);
                    var mechanoidChance = RNDSettings.MechanoidDeaths;
                    float chance;
                    if (___pawn.RaceProps.Animal)
                    {
                        chance = animalChance;
                    }
                    else if (___pawn.RaceProps.IsMechanoid)
                    {
                        chance = mechanoidChance;
                    }
                    else
                    {
                        chance = raiderChance;
                    }

                    if (Rand.Value <= chance)
                    {
                        if (deathless && !___pawn.Dead)
                        {
                            ___pawn.health.AddHediff(HediffDefOf.MissingBodyPart, ___pawn.health.hediffSet.GetBrain(),
                                dinfo);
                            return false;
                        }

                        ___pawn.Kill(dinfo);
                        return false;
                    }
                }

                // Vanilla 1.7 clears forceDowned once the pawn is downed
                __instance.forceDowned = false;
                AccessTools.Method(typeof(Pawn_HealthTracker), "MakeDowned")
                    .Invoke(__instance, [dinfo, hediff]);
                return false;
            }

            if (__instance.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
            {
                return false;
            }

            if (___pawn.carryTracker?.CarriedThing != null && ___pawn.jobs != null && ___pawn.CurJob != null)
            {
                ___pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
            }

            if (___pawn.equipment?.Primary == null)
            {
                return false;
            }

            if (___pawn.kindDef.destroyGearOnDrop)
            {
                ___pawn.equipment.DestroyEquipment(___pawn.equipment.Primary);
            }
            else if (___pawn.InContainerEnclosed)
            {
                ___pawn.equipment.TryTransferEquipmentToContainer(___pawn.equipment.Primary, ___pawn.holdingOwner);
            }
            else if (___pawn.SpawnedOrAnyParentSpawned)
            {
                ___pawn.equipment.TryDropEquipment(___pawn.equipment.Primary, out _, ___pawn.PositionHeld);
            }
            // Vanilla 1.7 moves a caravan pawn's weapon to its inventory instead of destroying it
            else if (___pawn.IsCaravanMember())
            {
                var primary = ___pawn.equipment.Primary;
                ___pawn.equipment.Remove(primary);
                if (!___pawn.inventory.innerContainer.TryAdd(primary))
                {
                    primary.Destroy();
                }
            }
            else
            {
                ___pawn.equipment.DestroyEquipment(___pawn.equipment.Primary);
            }

            return false;
        }

        if (__instance.ShouldBeDowned())
        {
            return false;
        }

        AccessTools.Method(typeof(Pawn_HealthTracker), "MakeUndowned")
            .Invoke(__instance, [hediff]);
        return false;
    }

    // Vanilla 1.7 ends with this crawl check, which the prefix skips when it returns false
    public static void Postfix(Pawn_HealthTracker __instance, bool __runOriginal, Pawn ___pawn, bool __state)
    {
        if (__runOriginal || !__state)
        {
            return;
        }

        if (__instance.Downed && __instance.couldCrawl && !__instance.CanCrawl && !___pawn.InBed())
        {
            ___pawn.pather?.StopDead();
            ___pawn.jobs?.StopAll();
            ___pawn.GetLord()?.Notify_PawnDowned(___pawn);
        }

        __instance.couldCrawl = __instance.CanCrawl;
    }
}