using Cards.CardUIDatas;
using Models.PlayerModels;
using Models.SpellPayloads;
using SpellBattle.Core.Rules;

namespace Models.EffectCommands
{
    // PlayerModel/SpellPayload를 조건 판정용 인터페이스로 감싸는 어댑터
    public sealed class SpellConditionContext : ISpellConditionContext
    {
        private readonly PlayerModel caster;
        private readonly PlayerModel target;
        private readonly SpellPayload payload;

        public SpellConditionContext(PlayerModel caster, PlayerModel target, SpellPayload payload)
        {
            this.caster = caster;
            this.target = target;
            this.payload = payload;
        }

        public Property PreviousSpellProperty => caster.LastProperty.Value;
        public Property CurrentSpellProperty => payload.MainProperty;
        public int CasterHealth => caster.CurrentHealth.Value;
        public int CasterShield => caster.Shield.Value;
        public int TargetHealth => target != null ? target.CurrentHealth.Value : 0;
        public int GetCasterStatusStack(StatusType type) => caster.GetStatusStack(type);
        public int GetTargetStatusStack(StatusType type) => target != null ? target.GetStatusStack(type) : 0;
    }
}
