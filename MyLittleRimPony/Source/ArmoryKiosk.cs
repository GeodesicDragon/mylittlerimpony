using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace MyLittleRimPony
{
    public sealed class ArmoryOffer
    {
        public ThingDef item;
        public ThingDef stuff;
        public int silverCost;
        public List<ResearchProjectDef> researchPrerequisites = new List<ResearchProjectDef>();

        internal int CurrentSilverCost => Prefs.DevMode ? 0 : silverCost;
        internal ThingDef Material => item.MadeFromStuff ? stuff ?? GenStuff.DefaultStuffFor(item) : null;

        internal string GetResearchLockReason()
        {
            if (Prefs.DevMode)
                return null;

            List<string> unfinished = researchPrerequisites
                .Where(project => !project.IsFinished)
                .Select(project => project.LabelCap.ToString())
                .ToList();

            return unfinished.Count == 0 ? null : $"Requires research: {string.Join(", ", unfinished)}";
        }

        internal string ConfigError()
        {
            if (item == null || (!item.IsWeapon && !item.IsApparel) || !item.HasComp<CompQuality>())
                return "MLRP_GladmaneCompQuality".Translate();

            if (silverCost <= 0)
                return "MLRP_GladmanePositiveCost".Translate(item.defName);

            ThingDef material = Material;
            if (item.MadeFromStuff && (material?.stuffProps == null || !material.stuffProps.CanMake(item)))
                return "MLRP_GladmaneInvalidMaterial".Translate(item.defName);

            if (!item.MadeFromStuff && stuff != null)
                return "MLRP_GladmaneNotStuffable".Translate(item.defName);

            return null;
        }
    }

    public sealed class CompProperties_Gladmane : CompProperties
    {
        public int masterworkChancePercent = 9;
        public int legendaryChancePercent = 1;
        public List<ArmoryOffer> offers = new List<ArmoryOffer>();

        public CompProperties_Gladmane()
        {
            compClass = typeof(CompArmoryKiosk);
        }

        internal bool ValidChances => legendaryChancePercent >= 0 && legendaryChancePercent <= 100
            && masterworkChancePercent >= 0 && masterworkChancePercent <= 100 - legendaryChancePercent;

        public override void DrawGhost(IntVec3 center, Rot4 rot, ThingDef thingDef, Color ghostCol,
            AltitudeLayer drawAltitude, Thing thing = null)
        {
            base.DrawGhost(center, rot, thingDef, ghostCol, drawAltitude, thing);

            CellRect footprint = GenAdj.OccupiedRect(center, rot, thingDef.Size);
            CompArmoryKiosk.DrawDeliveryCells(footprint, Find.CurrentMap);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string error in base.ConfigErrors(parentDef))
                yield return error;

            if (!ValidChances)
                yield return "MLRP_GladmaneChancesAddFailure".Translate();

            if (offers.Count == 0)
                yield return "MLRP_GladmaneChancesNoOffers".Translate();

            foreach (ArmoryOffer offer in offers)
            {
                string error = offer.ConfigError();
                if (error != null)
                    yield return error;
            }
        }
    }

    public sealed class CompArmoryKiosk : ThingComp
    {
        private CompProperties_Gladmane Props => (CompProperties_Gladmane)props;
        private bool CanTrade => parent.Spawned && parent.Faction == Faction.OfPlayer;

        public override void PostDrawExtraSelectionOverlays()
        {
            base.PostDrawExtraSelectionOverlays();

            if (parent.Spawned)
                DrawDeliveryCells(parent.OccupiedRect(), parent.Map);
        }

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            foreach (Gizmo gizmo in base.CompGetGizmosExtra())
                yield return gizmo;

            if (!CanTrade)
                yield break;

            var command = new Command_Action
            {
                defaultLabel = "MLRP_GladmaneDefaultLabel".Translate(),
                defaultDesc = "MLRP_GladmaneDefaultDesc".Translate(),
                icon = ThingDefOf.Silver.uiIcon,
                action = OpenOffers
            };

            if (!Props.ValidChances)
                command.Disable("MLRP_GladmaneInvalidChances".Translate());

            yield return command;
        }

        private void OpenOffers()
        {
            if (!CanTrade || !Props.ValidChances)
                return;

            long availableSilver = Prefs.DevMode ? 0 : GetSilver(parent.Map).Sum(stack => (long)stack.stackCount);
            var options = new List<FloatMenuOption>();

            foreach (ArmoryOffer offer in Props.offers)
            {
                if (offer.ConfigError() != null)
                    continue;

                ThingDef material = offer.Material;
                string label = material == null ? offer.item.LabelCap.ToString()
                    : $"{offer.item.LabelCap} ({material.LabelCap})";
                int silverCost = offer.CurrentSilverCost;
                label += silverCost == 0 ? " - Free (Dev Mode)" : $" - {silverCost:N0} silver";

                string researchLockReason = offer.GetResearchLockReason();
                if (researchLockReason != null)
                    options.Add(new FloatMenuOption($"{label} ({researchLockReason})", null));
                else if (availableSilver >= silverCost)
                    options.Add(new FloatMenuOption(label, () => Buy(offer)));
                else
                    options.Add(new FloatMenuOption(label + $" (have {availableSilver:N0})", null));
            }

            if (options.Count == 0)
                options.Add(new FloatMenuOption("Nothing is available right now.", null));

            Find.WindowStack.Add(new FloatMenu(options));
        }

        private void Buy(ArmoryOffer offer)
        {
            if (!CanTrade || !Props.ValidChances)
                return;

            string researchLockReason = offer.GetResearchLockReason();
            if (researchLockReason != null)
            {
                Messages.Message(researchLockReason, parent, MessageTypeDefOf.RejectInput);
                return;
            }

            Map map = parent.Map;
            int silverCost = offer.CurrentSilverCost;
            Thing[] silver = silverCost == 0 ? Array.Empty<Thing>() : GetSilver(map).ToArray();
            if (silver.Sum(stack => (long)stack.stackCount) < silverCost)
            {
                Messages.Message("MLRP_GladmaneInsufficientSilver".Translate(), parent, MessageTypeDefOf.RejectInput);
                return;
            }

            IntVec3 outputCell = GetDeliveryCells(parent.OccupiedRect(), map)
                .DefaultIfEmpty(IntVec3.Invalid)
                .First();
            if (!outputCell.IsValid)
            {
                Messages.Message("MLRP_GladmaneInsufficientSpace".Translate(), parent, MessageTypeDefOf.RejectInput);
                return;
            }

            Thing reward = ThingMaker.MakeThing(offer.item, offer.Material);
            CompQuality qualityComp = reward.TryGetComp<CompQuality>();
            if (qualityComp == null)
            {
                reward.Destroy();
                Messages.Message("MLRP_GladmaneNoQualityRating".Translate(), parent, MessageTypeDefOf.RejectInput);
                return;
            }

            QualityCategory quality = RollQuality();
            qualityComp.SetQuality(quality, ArtGenerationContext.Outsider);

            // Deliver first so a failed placement cannot charge the colony.
            if (!GenPlace.TryPlaceThing(reward, outputCell, map, ThingPlaceMode.Direct, out Thing delivered))
            {
                reward.Destroy();
                Messages.Message("MLRP_GladmaneDeliveryFailure".Translate(), parent, MessageTypeDefOf.RejectInput);
                return;
            }

            int remaining = silverCost;
            foreach (Thing stack in silver)
            {
                int payment = Math.Min(remaining, stack.stackCount);
                Thing spent = payment == stack.stackCount ? stack : stack.SplitOff(payment);
                spent.Destroy();
                remaining -= payment;
                if (remaining == 0)
                    break;
            }

            string price = silverCost == 0 ? "free (Dev Mode)" : $"{silverCost:N0} silver";
            Messages.Message($"Purchased {offer.item.label} ({quality.GetLabel()}) for {price}.",
                delivered, MessageTypeDefOf.PositiveEvent);
        }

        private static IEnumerable<IntVec3> GetDeliveryCells(CellRect footprint, Map map)
        {
            return footprint.AdjacentCellsCardinal.Where(cell => cell.InBounds(map) && cell.Standable(map)
                && cell.GetEdifice(map) == null && cell.GetFirstItem(map) == null);
        }

        internal static void DrawDeliveryCells(CellRect footprint, Map map)
        {
            if (map == null)
                return;

            List<IntVec3> backupCells = GetDeliveryCells(footprint, map).ToList();
            if (backupCells.Count == 0)
                return;

            IntVec3 nextCell = backupCells[0];
            backupCells.RemoveAt(0);

            if (backupCells.Count > 0)
                GenDraw.DrawFieldEdges(backupCells, Color.green);

            GenDraw.DrawFieldEdges(new List<IntVec3> { nextCell }, Color.cyan);
        }

        private static IEnumerable<Thing> GetSilver(Map map)
        {
            foreach (Thing stack in map.listerThings.ThingsOfDef(ThingDefOf.Silver))
            {
                if (!stack.IsInValidStorage() || stack.IsForbidden(Faction.OfPlayer))
                    continue;

                // Stockpile zones belong to the colony. Shelves must be player-owned.
                SlotGroup storage = map.haulDestinationManager.SlotGroupAt(stack.Position);
                if (storage?.parent is Zone_Stockpile || storage?.parent is Building shelf && shelf.Faction == Faction.OfPlayer)
                    yield return stack;
            }
        }

        private QualityCategory RollQuality()
        {
            int roll = Rand.Range(0, 100);
            if (roll < Props.legendaryChancePercent)
                return QualityCategory.Legendary;
            if (roll < Props.legendaryChancePercent + Props.masterworkChancePercent)
                return QualityCategory.Masterwork;
            return QualityCategory.Excellent;
        }
    }
}
