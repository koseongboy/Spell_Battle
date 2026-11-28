using System;
using System.Collections.Generic;
using Cards.EffectInfos;
using Cards.PlayableCards;
using Models.PlayerModels;
using Models.SpellPayloads;
using UnityEngine;

namespace Models.EffectCommands
{
    public sealed class EffectBuildContext
    {
        public PlayableCard Card;
        public EffectInfo Effect;
        public SpellPayload Payload;
        public PlayerModel Caster;
        public PlayerModel Enemy;
        public PlayerModel Target;
        public int Value1;
        public int Value2;
    }

    /// <summary>
    /// EffectType → EffectCommand 생성 규칙을 한 곳에 등록합니다.
    /// 새 효과를 추가할 때는 Builders에 한 줄만 추가하면 됩니다.
    /// </summary>
    public static class EffectCommandFactory
    {
        private static readonly Dictionary<EffectType, Func<EffectBuildContext, IEnumerable<EffectCommand>>> Builders =
            new Dictionary<EffectType, Func<EffectBuildContext, IEnumerable<EffectCommand>>>
            {
                // 데미지
                [EffectType.Damage] = c => c.Value1 > 0 ? One(new DamageCommand(c.Target, c.Value1)) : None(),
                [EffectType.DamageByShieldPercentage] = c => One(new DynamicDamageCommand(c.Target, DynamicValueType.CasterShield, c.Value1 / 100f)),
                [EffectType.DamageByPlayedPropertyAmount] = c => One(new DynamicDamageCommand(c.Target, DynamicValueType.SpellsCastOfProperty, c.Value1, c.Card.Prop)),
                [EffectType.ConsumeShieldForDamage] = c => One(new ConsumeShieldForDamageCommand(c.Target, Math.Max(1, c.Value1))),

                // 회복 / 보호막 (보호막은 음수 = 보호막 상실 허용)
                [EffectType.Heal] = c => c.Value1 > 0 ? One(new HealCommand(c.Target, c.Value1)) : None(),
                [EffectType.GainShield] = c => c.Value1 != 0 ? One(new ShieldCommand(c.Target, c.Value1)) : None(),

                // 상태이상
                [EffectType.AddStatus] = c => c.Effect.statusType != StatusType.None && c.Value1 != 0
                    ? One(new AddStatusCommand(c.Target, c.Effect.statusType, c.Value1, c.Value2))
                    : None(),
                [EffectType.ModifyStatusDuration] = c => One(new ManipulateStatusCommand(c.Target, c.Effect.statusType, StatusActionType.ExtendDuration, c.Value1)),
                [EffectType.MultiplyStatusDamage] = c => One(new ManipulateStatusCommand(c.Target, c.Effect.statusType, StatusActionType.DoubleStacks)),
                [EffectType.TriggerStatusInstantly] = c => One(new ManipulateStatusCommand(c.Target, c.Effect.statusType, StatusActionType.TriggerOnce)),
                // 상태이상을 가진 쪽(Target)의 스택을 소모하고, 피해는 항상 상대에게 줍니다. (화신: 적의 발화 / 연성: 내 응축)
                [EffectType.ConsumeStatusForDamage] = c => One(new DetonateStatusCommand(c.Target, c.Effect.statusType, c.Value1, c.Enemy)),

                // 카드 이동
                [EffectType.DrawCard] = c => One(new CardMovementCommand(c.Target, EffectType.DrawCard, c.Value1)),
                [EffectType.DiscardRandom] = c => One(new CardMovementCommand(c.Target, EffectType.DiscardRandom, c.Value1)),
                [EffectType.ShuffleSpecificCardToDeck] = c => One(new CardMovementCommand(c.Target, EffectType.ShuffleSpecificCardToDeck, c.Value1, c.Effect.specificCardId)),
                [EffectType.ShuffleSelfToDeck] = c =>
                {
                    // 덱으로 돌아가는 카드는 주문 종료 후 무덤에 들어가지 않습니다.
                    c.Payload.MarkReturnedToDeck(c.Card.Id);
                    return One(new CardMovementCommand(c.Caster, EffectType.ShuffleSelfToDeck, 1, sourceCardId: c.Card.Id));
                },
                [EffectType.ShuffleGraveToDeck] = c => One(new CardMovementCommand(c.Caster, EffectType.ShuffleGraveToDeck, c.Value1, propertyFilter: c.Card.Prop)),
                [EffectType.DestroyAllHand] = c => c.Effect.targetType == TargetType.All
                    ? new EffectCommand[] { new CardMovementCommand(c.Caster, EffectType.DestroyAllHand, 0), new CardMovementCommand(c.Enemy, EffectType.DestroyAllHand, 0) }
                    : One(new CardMovementCommand(c.Target, EffectType.DestroyAllHand, 0)),

                // 마나
                [EffectType.GainMana] = c => One(new ManaCommand(c.Target, c.Value1)),
                [EffectType.ConsumeAllManaForStatus] = c => One(new ConsumeAllManaForStatusCommand(c.Target, c.Effect.statusType, Math.Max(1, c.Value1), c.Value2 == 0 ? -1 : c.Value2)),

                // 시스템
                [EffectType.EndTurnInstantly] = c => One(new SystemControlCommand(c.Caster, EffectType.EndTurnInstantly, c.Payload.RequestEndTurn)),
            };

        // 커맨드를 만들지 않고 컴파일 전에 주문 속성 자체를 바꾸는 효과 (PlayableCard.ApplyPropertyModifiers에서 처리)
        private static readonly HashSet<EffectType> PropertyModifiers = new HashSet<EffectType>
        {
            EffectType.ChangeCurrentSpellProperty,
            EffectType.AddPropertyCountToSpell,
        };

        private static readonly HashSet<EffectType> warnedUnsupported = new HashSet<EffectType>();

        public static bool IsPropertyModifier(EffectType type) => PropertyModifiers.Contains(type);

        public static bool IsSupported(EffectType type) =>
            type == EffectType.None || Builders.ContainsKey(type) || PropertyModifiers.Contains(type);

        public static PlayerModel ResolveTarget(TargetType targetType, PlayerModel caster, PlayerModel enemy)
        {
            switch (targetType)
            {
                case TargetType.Enemy:
                case TargetType.EnemyDeck:
                case TargetType.EnemyHand:
                    return enemy;
                default:
                    return caster;
            }
        }

        public static IEnumerable<EffectCommand> Create(EffectBuildContext ctx)
        {
            if (ctx.Effect.effectType == EffectType.None) yield break;

            if (!Builders.TryGetValue(ctx.Effect.effectType, out var builder))
            {
                if (warnedUnsupported.Add(ctx.Effect.effectType))
                {
                    Debug.LogWarning($"[EffectCommandFactory] 아직 구현되지 않은 EffectType입니다: {ctx.Effect.effectType} (카드: {ctx.Card.Name})");
                }
                yield break;
            }

            foreach (var command in builder(ctx))
            {
                if (command == null) continue;
                command.Source = ctx.Caster;
                yield return command;
            }
        }

        private static IEnumerable<EffectCommand> One(EffectCommand command) => new[] { command };
        private static IEnumerable<EffectCommand> None() => Array.Empty<EffectCommand>();
    }
}
