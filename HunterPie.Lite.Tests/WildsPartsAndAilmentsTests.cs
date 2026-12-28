using HunterPie.Core.Game.Data.Definitions;
using HunterPie.Core.Game.Enums;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Definitions.Game;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Definitions.Monster;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Enemy;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Enemy.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HunterPie.Lite.Tests;

[TestClass]
public sealed class WildsPartsAndAilmentsTests
{
    [TestMethod]
    public void AilmentCounter_TracksActiveTransitions_AndInstantMaxBuildUpBumps()
    {
        var def = new AilmentDefinition { Id = 18, String = "AILMENT_FLASH" };
        var ailment = new MHWildsMonsterAilment(def);

        // Initial buildup state (0 procs)
        ailment.Update(new MHWildsBuildUp { Current = 0f, Max = 100f });
        ailment.Update(new MHWildsAilment { Id = 18, IsActive = 0, Timer = new MHWildsTimer { Current = 0f, Max = 10f } });
        Assert.AreEqual(0, ailment.Counter);

        // 1st proc via IsActive 0 -> 1
        ailment.Update(new MHWildsAilment { Id = 18, IsActive = 1, Timer = new MHWildsTimer { Current = 1f, Max = 10f } });
        Assert.AreEqual(1, ailment.Counter);

        // Immediate MaxBuildUp resistance bump right after IsActive should NOT double-count
        ailment.Update(new MHWildsBuildUp { Current = 0f, Max = 180f });
        Assert.AreEqual(1, ailment.Counter);

        // Test separate instant proc (e.g. Blast) detected purely via MaxBuildUp resistance increase
        var blastDef = new AilmentDefinition { Id = 9, String = "AILMENT_BLAST" };
        var blast = new MHWildsMonsterAilment(blastDef);
        blast.Update(new MHWildsBuildUp { Current = 95f, Max = 120f });
        Assert.AreEqual(0, blast.Counter);

        blast.Update(new MHWildsBuildUp { Current = 0f, Max = 210f });
        Assert.AreEqual(1, blast.Counter);

        // Test Parry (Offset) starting at Max=1 (real MH Wilds 1st-parry threshold!) -> jumps 1 -> 201 on 1st parry
        var offsetDef = new AilmentDefinition { Id = 25, String = "AILMENT_OFFSET" };
        var parry = new MHWildsMonsterAilment(offsetDef);
        parry.Update(new MHWildsBuildUp { Current = 0f, Max = 1f });
        Assert.AreEqual(0, parry.Counter);

        // 1st Parry instant proc: Max bumps 1 -> 201, BuildUp stays 0
        parry.Update(new MHWildsBuildUp { Current = 0f, Max = 201f });
        Assert.AreEqual(1, parry.Counter);

        // Before a partial 2nd-bar hit, fallback baseline still computes remaining hits (~3 with GS 100 baseline)
        var parrySnapEst = new HunterPie.Lite.Backend.AilmentSnapshot("AILMENT_OFFSET", "Parry", 0f, 201f, 0f, 0f, parry.Counter, false, 0, parry.LastHitDelta, FallbackHitDelta: 100f);
        Assert.IsTrue(parrySnapEst.IsHitCountMechanic);
        Assert.IsTrue(parrySnapEst.IsEstimatedHitCount);
        Assert.AreEqual(3, parrySnapEst.EstimatedHitsRemaining);

        // Partial hit lands (0 -> 100 out of 201): calibrates exact LastHitDelta=100, drops estimate flag, exact 2 hits left
        parry.Update(new MHWildsBuildUp { Current = 100f, Max = 201f });
        Assert.AreEqual(100f, parry.LastHitDelta, 0.01f);
        var parrySnapExact = new HunterPie.Lite.Backend.AilmentSnapshot("AILMENT_OFFSET", "Parry", 100f, 201f, 0f, 0f, parry.Counter, false, 0, parry.LastHitDelta, FallbackHitDelta: 100f);
        Assert.IsFalse(parrySnapExact.IsEstimatedHitCount);
        Assert.AreEqual(2, parrySnapExact.EstimatedHitsRemaining);
        Assert.IsFalse(parrySnapExact.IsAlmostReady);

        // Next hit brings it to 200/201 (1 hit left) -> IsAlmostReady == true!
        var parryAlmost = parrySnapExact with { BuildUp = 200f };
        Assert.AreEqual(1, parryAlmost.EstimatedHitsRemaining);
        Assert.IsTrue(parryAlmost.IsAlmostReady);

        // Capped final hit (100 -> 201 capped remainder 101 vs 151 capped remainder 51): should NOT shrink LastHitDelta!
        var parryCapTest = new MHWildsMonsterAilment(offsetDef);
        parryCapTest.Update(new MHWildsBuildUp { Current = 0f, Max = 151f });
        parryCapTest.Update(new MHWildsBuildUp { Current = 100f, Max = 151f });
        Assert.AreEqual(100f, parryCapTest.LastHitDelta, 0.01f);
        parryCapTest.Update(new MHWildsBuildUp { Current = 151f, Max = 151f });
        Assert.AreEqual(100f, parryCapTest.LastHitDelta, 0.01f);

        // Standard status >= 80% buildup -> IsAlmostReady == true (false at 50% or when active)
        var paraAlmost = new HunterPie.Lite.Backend.AilmentSnapshot("AILMENT_PARALYSIS", "Parálisis", 320f, 400f, 0f, 0f, 0, false, 0);
        Assert.IsTrue(paraAlmost.IsAlmostReady);
        Assert.IsFalse((paraAlmost with { BuildUp = 200f }).IsAlmostReady);
        Assert.IsFalse((paraAlmost with { IsActive = true }).IsAlmostReady);

        // Test Power Clash live Wilds pattern (RawId=27: Active=1 at BuildUp=100/100, then Active=0 & reset 0/200 -> MUST count once, not twice!)
        var clashDef = new AilmentDefinition { Id = 27, String = "AILMENT_POWERCLASH" };
        var clash = new MHWildsMonsterAilment(clashDef);
        clash.Update(new MHWildsAilment { Id = 27, IsActive = 0, Timer = new MHWildsTimer { Current = 0f, Max = 0f } });
        clash.Update(new MHWildsBuildUp { Current = 0f, Max = 100f });
        clash.Update(new MHWildsBuildUp { Current = 50f, Max = 100f });
        Assert.AreEqual(50f, clash.LastHitDelta, 0.01f);

        // Triggers Power Clash (Active=1, BuildUp=100/100)
        clash.Update(new MHWildsAilment { Id = 27, IsActive = 1, Timer = new MHWildsTimer { Current = 0f, Max = 0f } });
        clash.Update(new MHWildsBuildUp { Current = 100f, Max = 100f });
        Assert.AreEqual(1, clash.Counter);

        // Power Clash ends: Active=0 and bar resets 0/200 -> still Counter == 1 (no double-count!)
        clash.Update(new MHWildsAilment { Id = 27, IsActive = 0, Timer = new MHWildsTimer { Current = 0f, Max = 0f } });
        clash.Update(new MHWildsBuildUp { Current = 0f, Max = 200f });
        Assert.AreEqual(1, clash.Counter);

        // Test real memory-driven resistance cap detection (150 -> 300 -> stays 300 on full-bar reset => IsAtResistanceCap == true)
        var paraDef = new AilmentDefinition { Id = 5, String = "AILMENT_PARALYSIS" };
        var para = new MHWildsMonsterAilment(paraDef);
        para.Update(new MHWildsBuildUp { Current = 0f, Max = 150f });
        para.Update(new MHWildsBuildUp { Current = 140f, Max = 150f });
        para.Update(new MHWildsBuildUp { Current = 0f, Max = 300f }); // 1st proc bumped Max -> not capped
        Assert.AreEqual(1, para.Counter);
        Assert.IsFalse(para.IsAtResistanceCap);

        // Verify MHWildsMonsterAilment captures real InitialActiveDuration and shrinking LastActiveDuration
        var flashDecay = new MHWildsMonsterAilment(new AilmentDefinition { Id = 18, String = "AILMENT_FLASH" });
        flashDecay.Update(new MHWildsAilment { Id = 18, IsActive = 1, Timer = new MHWildsTimer { Current = 0.5f, Max = 12f } });
        flashDecay.Update(new MHWildsAilment { Id = 18, IsActive = 0, Timer = new MHWildsTimer { Current = 0f, Max = 12f } });
        Assert.AreEqual(12f, flashDecay.InitialActiveDuration, 0.01f);
        Assert.AreEqual(12f, flashDecay.LastActiveDuration, 0.01f);

        flashDecay.Update(new MHWildsAilment { Id = 18, IsActive = 1, Timer = new MHWildsTimer { Current = 0.5f, Max = 3.5f } });
        Assert.AreEqual(12f, flashDecay.InitialActiveDuration, 0.01f);
        Assert.AreEqual(3.5f, flashDecay.LastActiveDuration, 0.01f);

        var trapSnapFresh = new HunterPie.Lite.Backend.AilmentSnapshot("AILMENT_SHOCKTRAP", "T. Eléctrica", 0f, 0f, 0f, 12f, 1, false, 0, LastActiveDuration: 12f, InitialActiveDuration: 12f);
        var trapSnapMid = new HunterPie.Lite.Backend.AilmentSnapshot("AILMENT_SHOCKTRAP", "T. Eléctrica", 0f, 0f, 0f, 6f, 2, false, 0, LastActiveDuration: 6f, InitialActiveDuration: 12f);
        var trapSnapDepleted = new HunterPie.Lite.Backend.AilmentSnapshot("AILMENT_SHOCKTRAP", "T. Eléctrica", 0f, 0f, 0f, 3.5f, 3, false, 0, LastActiveDuration: 3.5f, InitialActiveDuration: 12f);
        Assert.IsFalse(trapSnapFresh.IsDurationDepleted);
        Assert.IsFalse(trapSnapMid.IsDurationDepleted);
        Assert.IsTrue(trapSnapDepleted.IsDurationDepleted);
    }

    [TestMethod]
    public void BreakableAndSeverableParts_TrackFullyBrokenAndThresholdCorrectly()
    {
        var headDef = new MonsterPartDefinition { String = "PART_HEAD" };
        var head = new MHWildsMonsterPart(headDef);

        // 30% remaining HP (<= 1/3 threshold -> visible)
        head.Update(new UpdatePartData
        {
            IsBreakable = true,
            IsSeverable = false,
            BreakMultiplier = 1,
            MaxBreaks = 1,
            Breaks = 0,
            Health = 300f,
            MaxHealth = 1000f,
            HealthResetCount = 0
        });
        Assert.AreEqual(PartType.Breakable, head.Type);
        Assert.IsFalse(head.IsFullyBroken);
        Assert.IsTrue(head.Health / head.MaxHealth <= (1f / 3f));

        // Part breaks (Breaks == MaxBreaks -> IsFullyBroken == true -> hidden!)
        head.Update(new UpdatePartData
        {
            IsBreakable = true,
            IsSeverable = false,
            BreakMultiplier = 1,
            MaxBreaks = 1,
            Breaks = 1,
            Health = 1000f,
            MaxHealth = 1000f,
            HealthResetCount = 1
        });
        Assert.IsTrue(head.IsFullyBroken);

        // Severable tail: visible until Breaks == MaxBreaks
        var tailDef = new MonsterPartDefinition { String = "PART_TAIL" };
        var tail = new MHWildsMonsterPart(tailDef);
        tail.Update(new UpdatePartData
        {
            IsBreakable = false,
            IsSeverable = true,
            BreakMultiplier = 1,
            MaxBreaks = 1,
            Breaks = 0,
            Health = 1200f,
            MaxHealth = 1800f,
            HealthResetCount = 0
        });
        Assert.AreEqual(PartType.Severable, tail.Type);
        Assert.IsFalse(tail.IsFullyBroken);
        Assert.AreEqual(1200f, tail.Sever);

        // Tail severed -> IsFullyBroken == true, Sever == 0
        tail.Update(new UpdatePartData
        {
            IsBreakable = false,
            IsSeverable = true,
            BreakMultiplier = 1,
            MaxBreaks = 1,
            Breaks = 1,
            Health = 0f,
            MaxHealth = 1800f,
            HealthResetCount = 1
        });
        Assert.IsTrue(tail.IsFullyBroken);
        Assert.AreEqual(0f, tail.Sever);
    }

    [TestMethod]
    public void AilmentHitEstimator_ConservativeWindow_NeverInflatesOnSpike()
    {
        var mountDef = new AilmentDefinition { Id = 13, String = "AILMENT_MOUNT" };
        var ailment = new MHWildsMonsterAilment(mountDef);

        // Start bar at 0/600
        ailment.Update(new MHWildsBuildUp { Current = 0f, Max = 600f });
        Assert.AreEqual(0f, ailment.LastHitDelta, 0.01f);

        // 1st hit: +100 -> window [100], lower-median = 100
        ailment.Update(new MHWildsBuildUp { Current = 100f, Max = 600f });
        Assert.AreEqual(100f, ailment.LastHitDelta, 0.01f);

        // Spike / multi-hit tick: +200 -> window [100, 200], lower-median index 0 = 100 (MUST NOT inflate!)
        ailment.Update(new MHWildsBuildUp { Current = 300f, Max = 600f });
        Assert.AreEqual(100f, ailment.LastHitDelta, 0.01f);

        // Capped smaller remainder hit (+51 reaching Max=351): ignored, stays 100
        ailment.Update(new MHWildsBuildUp { Current = 351f, Max = 351f });
        Assert.AreEqual(100f, ailment.LastHitDelta, 0.01f);

        // Reset bar to 0/700, two lighter hits (+50, +50) -> window [100, 200, 50, 50] -> sorted [50, 50, 100, 200], index 1 = 50
        ailment.Update(new MHWildsBuildUp { Current = 0f, Max = 700f });
        ailment.Update(new MHWildsBuildUp { Current = 50f, Max = 700f });
        ailment.Update(new MHWildsBuildUp { Current = 100f, Max = 700f });
        Assert.AreEqual(50f, ailment.LastHitDelta, 0.01f);
    }
}
