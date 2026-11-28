using Cards.CardUIDatas;
using Cards.EffectInfos;
using Models.PlayerModels;

namespace SpellBattle.Core.Rules
{
    // 조건 판정에 필요한 전투 상태를 제공하는 인터페이스 (네트워크 모델과 분리하여 테스트 가능하게 함)
    public interface ISpellConditionContext
    {
        Property PreviousSpellProperty { get; }
        Property CurrentSpellProperty { get; }
        int CasterHealth { get; }
        int CasterShield { get; }
        int TargetHealth { get; }
        int GetCasterStatusStack(StatusType type);
        int GetTargetStatusStack(StatusType type);
    }

    public struct ConditionSpec
    {
        public ConditionType Type;
        public Property Property;
        public StatusType Status;
        public int Threshold;
    }

    public static class ConditionEvaluator
    {
        public static bool IsSupported(ConditionType type) => type != ConditionType.IsComboAttack;

        public static bool IsMet(ConditionSpec spec, ISpellConditionContext ctx)
        {
            switch (spec.Type)
            {
                case ConditionType.None: return true;
                case ConditionType.PrevPropertyMatch: return ctx.PreviousSpellProperty == spec.Property;
                case ConditionType.CurrentPropertyMatch: return ctx.CurrentSpellProperty == spec.Property;
                case ConditionType.TargetHasStatus: return spec.Status != StatusType.None && ctx.GetTargetStatusStack(spec.Status) > 0;
                case ConditionType.TargetHPBelow: return ctx.TargetHealth <= spec.Threshold;
                case ConditionType.CasterHPBelow: return ctx.CasterHealth <= spec.Threshold;
                case ConditionType.CasterShieldAbove: return ctx.CasterShield > spec.Threshold;
                case ConditionType.ProphecyAbove: return ctx.GetCasterStatusStack(StatusType.Prophecy) >= spec.Threshold;
                default: return false; // IsComboAttack 등 아직 정의되지 않은 조건은 충족되지 않은 것으로 처리
            }
        }
    }

    public struct EffectValues
    {
        public bool ShouldApply;
        public int Value1;
        public int Value2;
    }

    public static class EffectValueResolver
    {
        /// <summary>
        /// 조건 충족 여부에 따라 최종 수치를 결정합니다.
        /// - 조건 충족 + 조건부 수치 사용: 조건부 수치로 대체
        /// - 조건 미충족 + 조건부 수치 미사용: 효과 자체를 발동하지 않음 (조건이 '발동 조건'인 경우)
        /// </summary>
        public static EffectValues Resolve(bool hasCondition, bool isConditionMet, bool useConditionalValues,
            int value1, int value2, int conditionalValue1, int conditionalValue2)
        {
            if (hasCondition && !isConditionMet && !useConditionalValues)
            {
                return new EffectValues { ShouldApply = false };
            }

            bool useConditional = hasCondition && isConditionMet && useConditionalValues;
            return new EffectValues
            {
                ShouldApply = true,
                Value1 = useConditional ? conditionalValue1 : value1,
                Value2 = useConditional ? conditionalValue2 : value2,
            };
        }
    }
}
