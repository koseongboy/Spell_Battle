using System;
using Models.PlayerModels;

namespace SpellBattle.Core.Rules
{
    // 피해를 받는 대상이 가진 수치 변조 상태이상 값 (모두 % 또는 배수 스택)
    public struct DefenderModifiers
    {
        public int TurnReductionPct;     // DamageReduction_Turn
        public int HitReductionPct;      // DamageReduction_Hit
        public int IgniteMultiplier;     // IgniteDamageMultiplier
        public int ReductionPct;         // DamageReduction
        public int ReflectPct;           // DamageReflect
    }

    // 피해를 주는 쪽(시전자)의 수치 변조 상태이상 값
    public struct AttackerModifiers
    {
        public int DamageBonusPct;       // DamageMultiplier (피해량 +%)
        public int LifestealPct;         // Lifesteal (준 피해의 %만큼 회복)
    }

    public struct DamageResult
    {
        public int FinalDamage;          // 보호막 적용 전 최종 피해량
        public int ShieldAfter;
        public int HealthLoss;
        public int ReflectDamage;        // 공격자에게 되돌려줄 피해량 (Direct 피해만)
        public int LifestealHeal;        // 공격자가 회복할 양 (Direct 피해만)
        public bool ConsumedHitReduction;
    }

    public static class DamageCalculator
    {
        /// <summary>
        /// 피해 수정자 적용 순서: 공격자 피해 증가 → 턴 감소 → 횟수 감소 → 발화 배수 → 일반 감소 → (반사/흡혈 계산) → 보호막 흡수
        /// 공격자 수정자(피해 증가/흡혈)는 Direct 피해에만 적용됩니다.
        /// </summary>
        public static DamageResult Calculate(int amount, DamageType type, DefenderModifiers mods, int currentShield,
            AttackerModifiers attacker = default)
        {
            var result = new DamageResult();
            int damage = Math.Max(0, amount);

            if (type == DamageType.Direct && attacker.DamageBonusPct > 0)
            {
                damage = RoundHalfToEven(damage * (100f + attacker.DamageBonusPct) / 100f);
            }

            if (mods.TurnReductionPct > 0) damage = ApplyReduction(damage, mods.TurnReductionPct);

            if (mods.HitReductionPct > 0)
            {
                damage = ApplyReduction(damage, mods.HitReductionPct);
                result.ConsumedHitReduction = true;
            }

            if (type == DamageType.Ignite && mods.IgniteMultiplier > 0) damage *= mods.IgniteMultiplier;

            if (mods.ReductionPct > 0) damage = ApplyReduction(damage, mods.ReductionPct);

            if (mods.ReflectPct > 0 && type == DamageType.Direct)
            {
                result.ReflectDamage = RoundHalfToEven(damage * (mods.ReflectPct / 100f));
            }

            if (attacker.LifestealPct > 0 && type == DamageType.Direct)
            {
                result.LifestealHeal = RoundHalfToEven(damage * (attacker.LifestealPct / 100f));
            }

            result.FinalDamage = damage;
            int absorbed = Math.Min(Math.Max(0, currentShield), damage);
            result.ShieldAfter = Math.Max(0, currentShield) - absorbed;
            result.HealthLoss = damage - absorbed;
            return result;
        }

        /// <summary>
        /// 보호막 획득량에 증가율(%)을 적용합니다. 보호막을 잃는 경우(음수)에는 증가율을 적용하지 않습니다.
        /// </summary>
        public static int ApplyShieldBoost(int amount, int boostPct)
        {
            if (boostPct <= 0 || amount <= 0) return amount;
            return RoundHalfToEven(amount * (1f + boostPct / 100f));
        }

        private static int ApplyReduction(int damage, int pct) => RoundHalfToEven(damage * (100f - pct) / 100f);

        // UnityEngine.Mathf.RoundToInt와 동일한 반올림(은행가 반올림)을 사용해 기존 결과를 보존합니다.
        private static int RoundHalfToEven(float value) => (int)Math.Round(value, MidpointRounding.ToEven);
    }
}
