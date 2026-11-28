using System.Collections.Generic;
using Cards.CardUIDatas;
using Cards.EffectInfos;
using Models.CardModels;
using Models.PlayerModels;
using Models.TurnModel;
using NUnit.Framework;
using SpellBattle.Core.Audio;
using SpellBattle.Core.Rules;

namespace SpellBattle.Core.Tests
{
    public class MainPropertyResolverTests
    {
        [Test]
        public void Tie_PrefersPropertyCastFirst()
        {
            var history = new List<Property> { Property.Water, Property.Fire, Property.Fire, Property.Water };
            Assert.AreEqual(Property.Water, MainPropertyResolver.Resolve(history));
        }

        [Test]
        public void ForcedProperty_OverridesMajority()
        {
            var history = new List<Property> { Property.Fire, Property.Fire };
            Assert.AreEqual(Property.Water, MainPropertyResolver.Resolve(history, Property.Water));
        }
    }

    public class DeckRulesTests
    {
        [Test]
        public void Sanitize_RemovesUnknownCardsAndExtraCopies()
        {
            var deck = new[] { 1, 1, 1, 1, 999, 2 };
            List<int> result = DeckRules.Sanitize(deck, id => id != 999, out int removed);

            CollectionAssert.AreEqual(new[] { 1, 1, 1, 2 }, result);
            Assert.AreEqual(2, removed);
        }

        [Test]
        public void Sanitize_CapsDeckSize()
        {
            var deck = new List<int>();
            for (int i = 0; i < DeckRules.MaxDeckSize + 5; i++) deck.Add(i);

            List<int> result = DeckRules.Sanitize(deck, null, out int removed);

            Assert.AreEqual(DeckRules.MaxDeckSize, result.Count);
            Assert.AreEqual(5, removed);
        }
    }

    public class DamageCalculatorTests
    {
        [Test]
        public void Shield_AbsorbsBeforeHealth()
        {
            DamageResult r = DamageCalculator.Calculate(7, DamageType.Direct, default, currentShield: 5);
            Assert.AreEqual(0, r.ShieldAfter);
            Assert.AreEqual(2, r.HealthLoss);
        }

        [Test]
        public void IgniteMultiplier_OnlyAffectsIgniteDamage()
        {
            var mods = new DefenderModifiers { IgniteMultiplier = 2 };
            Assert.AreEqual(6, DamageCalculator.Calculate(3, DamageType.Ignite, mods, 0).HealthLoss);
            Assert.AreEqual(3, DamageCalculator.Calculate(3, DamageType.Direct, mods, 0).HealthLoss);
        }

        [Test]
        public void HitReduction_IsReportedAsConsumed_AndReflectOnlyOnDirect()
        {
            var mods = new DefenderModifiers { HitReductionPct = 30, ReflectPct = 50 };

            DamageResult direct = DamageCalculator.Calculate(10, DamageType.Direct, mods, 0);
            Assert.AreEqual(7, direct.FinalDamage);
            Assert.IsTrue(direct.ConsumedHitReduction);
            Assert.AreEqual(4, direct.ReflectDamage); // 3.5 -> 4 (은행가 반올림)

            Assert.AreEqual(0, DamageCalculator.Calculate(10, DamageType.Ignite, mods, 0).ReflectDamage);
        }

        [Test]
        public void NegativeDamage_DoesNotHeal()
        {
            Assert.AreEqual(0, DamageCalculator.Calculate(-5, DamageType.Direct, default, 0).HealthLoss);
        }

        [Test]
        public void AttackerBonusAndLifesteal_ApplyOnlyToDirectDamage()
        {
            var attacker = new AttackerModifiers { DamageBonusPct = 50, LifestealPct = 50 };

            DamageResult direct = DamageCalculator.Calculate(4, DamageType.Direct, default, 0, attacker);
            Assert.AreEqual(6, direct.FinalDamage);
            Assert.AreEqual(3, direct.LifestealHeal);

            DamageResult ignite = DamageCalculator.Calculate(4, DamageType.Ignite, default, 0, attacker);
            Assert.AreEqual(4, ignite.FinalDamage);
            Assert.AreEqual(0, ignite.LifestealHeal);
        }

        [Test]
        public void ShieldBoost_IsNotAppliedToShieldLoss()
        {
            Assert.AreEqual(15, DamageCalculator.ApplyShieldBoost(10, 50));
            Assert.AreEqual(-5, DamageCalculator.ApplyShieldBoost(-5, 50));
        }
    }

    public class ConditionEvaluatorTests
    {
        private class FakeContext : ISpellConditionContext
        {
            public Property PreviousSpellProperty { get; set; }
            public Property CurrentSpellProperty { get; set; }
            public int CasterHealth { get; set; } = 30;
            public int CasterShield { get; set; }
            public int TargetHealth { get; set; } = 30;
            public int CasterProphecy;
            public int TargetIgnite;
            public int GetCasterStatusStack(StatusType type) => type == StatusType.Prophecy ? CasterProphecy : 0;
            public int GetTargetStatusStack(StatusType type) => type == StatusType.Ignite ? TargetIgnite : 0;
        }

        [Test]
        public void ThresholdConditions_UseInclusiveOrExclusiveBoundsAsDesigned()
        {
            var ctx = new FakeContext { CasterHealth = 10, CasterShield = 0, CasterProphecy = 10 };

            Assert.IsTrue(ConditionEvaluator.IsMet(new ConditionSpec { Type = ConditionType.CasterHPBelow, Threshold = 10 }, ctx));
            Assert.IsFalse(ConditionEvaluator.IsMet(new ConditionSpec { Type = ConditionType.CasterShieldAbove, Threshold = 0 }, ctx));
            Assert.IsTrue(ConditionEvaluator.IsMet(new ConditionSpec { Type = ConditionType.ProphecyAbove, Threshold = 10 }, ctx));
        }

        [Test]
        public void TargetHasStatus_RequiresConfiguredStatus()
        {
            var ctx = new FakeContext { TargetIgnite = 2 };

            Assert.IsTrue(ConditionEvaluator.IsMet(new ConditionSpec { Type = ConditionType.TargetHasStatus, Status = StatusType.Ignite }, ctx));
            Assert.IsFalse(ConditionEvaluator.IsMet(new ConditionSpec { Type = ConditionType.TargetHasStatus, Status = StatusType.None }, ctx));
        }

        [Test]
        public void ValueResolver_SkipsGatedEffectWhenConditionUnmet()
        {
            Assert.IsFalse(EffectValueResolver.Resolve(true, false, false, 3, 0, 0, 0).ShouldApply);

            EffectValues met = EffectValueResolver.Resolve(true, true, true, 0, 0, 50, 1);
            Assert.IsTrue(met.ShouldApply);
            Assert.AreEqual(50, met.Value1);

            EffectValues unmet = EffectValueResolver.Resolve(true, false, true, 2, 2, 4, 0);
            Assert.AreEqual(2, unmet.Value1);
        }
    }

    public class SpellSubmissionRulesTests
    {
        private static SpellSubmission Valid() => new SpellSubmission {
            IsSendersTurn = true, Phase = GamePhase.Incantation, CasterFound = true,
            CardCount = 2, AllCardsInHand = true, AllCardsExist = true, TotalCost = 3, CasterMana = 3,
        };

        [Test]
        public void ValidSubmission_IsAccepted()
        {
            Assert.IsNull(SpellSubmissionRules.GetRejectReason(Valid()));
        }

        [Test]
        public void CheatingSubmissions_AreRejected()
        {
            var notInHand = Valid(); notInHand.AllCardsInHand = false;
            var tooExpensive = Valid(); tooExpensive.CasterMana = 2;
            var wrongPhase = Valid(); wrongPhase.Phase = GamePhase.Select;
            var duplicate = Valid(); duplicate.IsResolvingAnotherSpell = true;

            Assert.IsNotNull(SpellSubmissionRules.GetRejectReason(notInHand));
            Assert.IsNotNull(SpellSubmissionRules.GetRejectReason(tooExpensive));
            Assert.IsNotNull(SpellSubmissionRules.GetRejectReason(wrongPhase));
            Assert.IsNotNull(SpellSubmissionRules.GetRejectReason(duplicate));
        }
    }

    public class WavUtilityTests
    {
        [Test]
        public void EncodeThenDecode_RoundTripsSamplesAndFormat()
        {
            var samples = new[] { 0f, 0.5f, -0.5f, 1f, -1f, 0.25f };
            byte[] wav = WavUtility.EncodePcm16(samples, 4, channels: 2, frequency: 22050);

            Assert.IsTrue(WavUtility.TryDecodePcm16(wav, out float[] decoded, out int channels, out int frequency));
            Assert.AreEqual(2, channels);
            Assert.AreEqual(22050, frequency);
            Assert.AreEqual(4, decoded.Length); // sampleCount만큼만 인코딩됨
            for (int i = 0; i < decoded.Length; i++) Assert.AreEqual(samples[i], decoded[i], 1e-3f);
        }

        [Test]
        public void Analysis_FindsLastAudibleSampleAndSilence()
        {
            var samples = new[] { 0f, 0.5f, 0.01f, 0f };
            Assert.AreEqual(1, AudioAnalysis.LastAudibleSampleIndex(samples, 0.02f));
            Assert.IsFalse(AudioAnalysis.IsSilent(samples, 0.02f));
            Assert.IsTrue(AudioAnalysis.IsSilent(new[] { 0.01f, -0.01f }, 0.02f));
        }
    }

    public class PhaseFlowTests
    {
        [Test]
        public void Battle_GoesToEndGameOnlyWhenSomeoneDied()
        {
            Assert.AreEqual(GamePhase.EndGame, PhaseFlow.GetNextPhase(GamePhase.Battle, true));
            Assert.AreEqual(GamePhase.Select, PhaseFlow.GetNextPhase(GamePhase.Battle, false));
        }

        [Test]
        public void Client_CannotJumpToArbitraryPhase()
        {
            Assert.IsTrue(PhaseFlow.IsClientRequestAllowed(GamePhase.Select, GamePhase.End));
            Assert.IsFalse(PhaseFlow.IsClientRequestAllowed(GamePhase.Select, GamePhase.EndGame));
            Assert.IsFalse(PhaseFlow.IsClientRequestAllowed(GamePhase.Battle, GamePhase.End));
        }
    }
}
