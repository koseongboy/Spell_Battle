using UnityEngine;
using Cards.CardUIDatas;
using Cards.EffectInfos;
using Models.EffectCommands;
using Models.PlayerModels;
using Models.SpellPayloads;
using SpellBattle.Core.Rules;

namespace Cards.PlayableCards
{
    [CreateAssetMenu(fileName = "NewPlayableCard", menuName = "Cards/PlayableCard")]
    public class PlayableCard : ScriptableObject
    {
        [Header("카드 데이터 연결")]
        public CardUIData uiData; 

        // 카드의 고유 ID를 쉽게 꺼내기 위한 헬퍼 프로퍼티
        public int Id => uiData.id;
        public string Name => uiData.wordName;
        public int Cost => uiData.cost;
        public Property Prop => uiData.property;

        // 실제 발동 로직 (자식 클래스들이 반드시 구현해야 함)
        public void AddToPayload(SpellPayload payload, PlayerModel caster, PlayerModel enemy)
        {
            if (uiData == null)
            {
                Debug.LogError($"[PlayableCard 에러] {this.name} 카드의 uiData가 인스펙터에 연결되지 않았습니다!");
                return;
            }
            payload.AddWord(Name);
            payload.EnqueuePendingCard(this); // 카드 등록 + 속성 집계는 Enqueue에서 한 번만 수행
        }

        // 컴파일 전에 주문의 속성 집계 자체를 바꾸는 효과 (신비: 속성 강제, 해일: 속성 개수 추가)
        public void ApplyPropertyModifiers(SpellPayload payload)
        {
            if (uiData.Effects == null) return;

            foreach (var effect in uiData.Effects)
            {
                switch (effect.effectType)
                {
                    case EffectType.ChangeCurrentSpellProperty:
                        payload.ForceMainProperty(Prop);
                        break;
                    case EffectType.AddPropertyCountToSpell:
                        // 카드 자신이 이미 1개로 집계되었으므로 나머지만 추가
                        payload.AddProperty(Prop, Mathf.Max(0, effect.value1 - 1));
                        break;
                }
            }
        }

        public void ApplyCardEffects(SpellPayload payload, PlayerModel caster, PlayerModel enemy) {
            
            if (uiData.Effects == null) return;

            foreach (var effect in uiData.Effects)
            {
                if (EffectCommandFactory.IsPropertyModifier(effect.effectType)) continue;

                PlayerModel target = EffectCommandFactory.ResolveTarget(effect.targetType, caster, enemy);

                // 1. 조건 검사
                var condition = new ConditionSpec {
                    Type = effect.condition,
                    Property = effect.conditionProperty,
                    Status = effect.conditionStatus,
                    Threshold = effect.conditionThreshold,
                };
                bool isConditionMet = ConditionEvaluator.IsMet(condition, new SpellConditionContext(caster, target, payload));

                // 2. 최종 수치 결정 (조건 미충족 시 발동하지 않는 효과는 건너뜀)
                EffectValues values = EffectValueResolver.Resolve(
                    effect.condition != ConditionType.None, isConditionMet, effect.useConditionalValues,
                    effect.value1, effect.value2, effect.conditionalValue1, effect.conditionalValue2);
                if (!values.ShouldApply) continue;

                // 3. 효과 종류에 따른 Command 생성
                var context = new EffectBuildContext {
                    Card = this,
                    Effect = effect,
                    Payload = payload,
                    Caster = caster,
                    Enemy = enemy,
                    Target = target,
                    Value1 = values.Value1,
                    Value2 = values.Value2,
                };
                foreach (var command in EffectCommandFactory.Create(context))
                {
                    payload.AddCommand(command);
                }
            }
        }
    }
}