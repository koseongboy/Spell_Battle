using System;
using Cards.CardUIDatas;
using Cards.EffectInfos;
using UnityEngine;
using Models.PlayerModels;
using StatusType = Models.PlayerModels.StatusType;
using System.Collections;

namespace Models.EffectCommands
{
    public enum VFXType {
        None, Damage, DynamicDamage, Heal, Shield, AddStatus, DetonateStatus, CardMovement, ManaGain, ManaLoss, SystemControl, CostUp, CostDown
    }

    // 커맨드 실행 우선순위 (값이 낮을수록 먼저 실행)
    // 카드 영창 순서와 무관하게 "상태 부여 → 피해 → 기폭" 같은 일관된 해석 순서를 보장한다.
    public enum CommandPriority
    {
        ManaAndSystem = 0,     // 마나 증감, 코스트 변경 등 시스템 처리
        CardMovement = 10,     // 드로우, 버리기, 덱 섞기 등 카드 위치 이동
        StatusApply = 20,      // 버프/디버프, 보호막 부여 (예: 잔불의 발화)
        DamageAndHeal = 30,    // 현재 상태를 참조하는 동적 피해 (DynamicDamageCommand)
        StatusDetonate = 40,   // 상태이상 소모·기폭·조작 (예: 홍련)
        CombatAction = 50,     // 고정 수치 피해 및 회복
        LateSystem = 100       // 턴 즉시 종료 등 마지막에 처리할 효과 (예: 대격변)
    }

    // 커맨드 실행 전 연출(VFX/RPC)을 담당하는 쪽. 커맨드(모델)는 연출 구현을 직접 알지 못합니다.
    public interface IBattleEffectPresenter
    {
        IEnumerator PlayEffect(VFXType vfxType, StatusType relatedStatus, PlayerModel target);
    }
    
    public abstract class EffectCommand : IComparable<EffectCommand>
    {
        protected PlayerModel target;

        // 효과를 발동한 플레이어 (피해 증가/반사/흡혈 계산에 사용). 팩토리가 설정합니다.
        public PlayerModel Source { get; set; }

        public virtual CommandPriority Priority => CommandPriority.DamageAndHeal;
        public virtual VFXType MyVFXType => VFXType.None;
        public virtual StatusType RelatedStatus => StatusType.None;
        protected virtual PlayerModel VFXTarget => target;

        public EffectCommand(PlayerModel target)
        {
            this.target = target;
        }

        public virtual IEnumerator ExecuteRoutine(float multiplier = 1.0f, IBattleEffectPresenter presenter = null)
        {
            // 1. 연출 담당에게 VFX 재생을 요청하고 끝날 때까지 기다립니다.
            if (presenter != null && MyVFXType != VFXType.None && VFXTarget != null)
            {
                yield return presenter.PlayEffect(MyVFXType, RelatedStatus, VFXTarget);
            }

            // 2. 이펙트 재생이 끝나면 실제 데미지/힐 로직을 실행합니다.
            Execute(multiplier);
        }
        
        protected abstract void Execute(float multiplier = 1.0f); //multiplier는 llm 평가 받고 곱해지는 계수
        
        // C# 내장 Sort()를 위한 비교 로직
        public int CompareTo(EffectCommand other)
        {
            if (other == null) return 1;
            return Priority.CompareTo(other.Priority);
        }

        protected static int Scale(int value, float multiplier) => Mathf.RoundToInt(value * multiplier);
    }

    // [1] 데미지 커맨드 (만조, 붕괴, 갈망 등 모든 데미지)
    public class DamageCommand : EffectCommand
    {
        public override CommandPriority Priority => CommandPriority.CombatAction;
        private int amount;
        public override VFXType MyVFXType => VFXType.Damage;

        public DamageCommand(PlayerModel target, int amount) : base(target)
        {
            this.amount = amount;
        }

        protected override void Execute(float multiplier = 1.0f) 
        { 
            target.TakeDamage(Scale(amount, multiplier), DamageType.Direct, Source); 
        }
    }

    // [2] 회복 커맨드 (박동, 원초, 영령 등)
    public class HealCommand : EffectCommand
    {
        public override CommandPriority Priority => CommandPriority.CombatAction;
        private int amount;
        public override VFXType MyVFXType => VFXType.Heal;

        public HealCommand(PlayerModel target, int amount) : base(target)
        {
            this.amount = amount;
        }

        protected override void Execute(float multiplier = 1.0f) 
        { 
            target.Heal(Scale(amount, multiplier)); 
        }
    }

    // [3] 보호막 커맨드 (지맥, 지평, 신념 등)
    public class ShieldCommand : EffectCommand
    {
        public override CommandPriority Priority => CommandPriority.StatusApply;
        private int amount;
        public override VFXType MyVFXType => VFXType.Shield;

        public ShieldCommand(PlayerModel target, int amount) : base(target)
        {
            this.amount = amount;
        }

        protected override void Execute(float multiplier = 1.0f) 
        { 
            target.AddShield(Scale(amount, multiplier)); 
        }
    }

    // [4] 상태 이상 부여 (잔불, 혹한, 충전, 마안 등 모든 버프/디버프)
    public class AddStatusCommand : EffectCommand
    {
        public override CommandPriority Priority => CommandPriority.StatusApply;
        private StatusType status;
        public override VFXType MyVFXType => VFXType.AddStatus;
        public override StatusType RelatedStatus => status;
        private int stack;
        private int duration;

        public AddStatusCommand(PlayerModel target, StatusType status, int stack, int duration) : base(target)
        {
            this.status = status;
            this.stack = stack;
            this.duration = duration;
        }

        protected override void Execute(float multiplier = 1.0f) 
        { 
            // 스택(중첩수)에 multiplier를 적용합니다. 지속 턴 수(duration)는 곱하지 않는 것이 기획상 안전합니다.
            target.AddStatus(status, Scale(stack, multiplier), duration); 
        }
    }

    // [5] 상태 이상 소모/기폭 (화신, 연성, 인과, 대폭발)
    // holder의 해당 상태이상 스택을 모두 소모하고, (소모 스택 × damagePerStack) 만큼 damageTarget에게 피해를 줍니다.
    public class DetonateStatusCommand : EffectCommand
    {
        public override CommandPriority Priority => CommandPriority.StatusDetonate;
        private StatusType status;
        private int damagePerStack;
        private PlayerModel damageTarget;
        public override VFXType MyVFXType => VFXType.DetonateStatus;
        public override StatusType RelatedStatus => status;

        public DetonateStatusCommand(PlayerModel holder, StatusType status, int damagePerStack = 0, PlayerModel damageTarget = null) : base(holder)
        {
            this.status = status;
            this.damagePerStack = damagePerStack;
            this.damageTarget = damageTarget;
        }

        protected override void Execute(float multiplier = 1.0f) 
        { 
            int consumed = target.ConsumeAllStatus(status);
            if (damageTarget != null && damagePerStack > 0 && consumed > 0)
            {
                damageTarget.TakeDamage(Scale(consumed * damagePerStack, multiplier), DamageType.Direct, Source);
            }
        }
    }

    // [6] 카드 이동/조작 커맨드 (창궁, 허공, 침잠, 심연, 대격변 등)
    public class CardMovementCommand : EffectCommand
    {
        public override CommandPriority Priority => CommandPriority.CardMovement;
        public override VFXType MyVFXType => VFXType.CardMovement;
        private EffectType moveType; 
        private int count;
        private string specificCardId;
        private int sourceCardId;
        private Property propertyFilter;

        public CardMovementCommand(PlayerModel target, EffectType moveType, int count, string specificCardId = "",
            int sourceCardId = -1, Property propertyFilter = Property.None) : base(target)
        {
            this.moveType = moveType;
            this.count = count;
            this.specificCardId = specificCardId;
            this.sourceCardId = sourceCardId;
            this.propertyFilter = propertyFilter;
        }

        public override IEnumerator ExecuteRoutine(float multiplier = 1.0f, IBattleEffectPresenter presenter = null)
        {
            // TODO: DOTween 기반 카드 이동 애니메이션
            yield return new WaitForSeconds(0.1f);
            Execute(multiplier);
        }

        protected override void Execute(float multiplier = 1.0f) 
        { 
            target.ProcessCardMovement(moveType, count, specificCardId, sourceCardId, propertyFilter); 
        }
    }

    // [7] 마나 조작 커맨드 (명상, 깨우침 등)
    public class ManaCommand : EffectCommand
    {
        public override CommandPriority Priority => CommandPriority.ManaAndSystem;
        private int amount; 
        public override VFXType MyVFXType => amount > 0 ? VFXType.ManaGain : VFXType.ManaLoss;
        public ManaCommand(PlayerModel target, int amount) : base(target)
        {
            this.amount = amount;
        }

        protected override void Execute(float multiplier = 1.0f) 
        { 
            // 마나는 고정 자원이므로 배율 미적용 (양수: 회복, 음수: 소모)
            if (amount > 0)
            {
                target.ManaHeal(amount); 
            }
            else
            {
                target.TryUseMana(-amount); 
            }
        }
    }

    // [8] 보유 마나를 모두 소모하고 소모량 × perMana 만큼 상태이상 부여 (광신도)
    public class ConsumeAllManaForStatusCommand : EffectCommand
    {
        public override CommandPriority Priority => CommandPriority.ManaAndSystem;
        public override VFXType MyVFXType => VFXType.ManaLoss;
        public override StatusType RelatedStatus => status;
        private StatusType status;
        private int perMana;
        private int duration;

        public ConsumeAllManaForStatusCommand(PlayerModel target, StatusType status, int perMana, int duration) : base(target)
        {
            this.status = status;
            this.perMana = perMana;
            this.duration = duration;
        }

        protected override void Execute(float multiplier = 1.0f)
        {
            int consumed = target.ConsumeAllMana();
            if (consumed > 0) target.AddStatus(status, consumed * perMana, duration);
        }
    }

    // [9] 특수 시스템 제어 (대폭발, 낙원의 턴 즉시 종료 등)
    public class SystemControlCommand : EffectCommand
    {
        public override CommandPriority Priority => CommandPriority.LateSystem; 
        private EffectType systemAction;
        private Action onEndTurnRequested;
        public override VFXType MyVFXType => VFXType.SystemControl;

        public SystemControlCommand(PlayerModel target, EffectType systemAction, Action onEndTurnRequested) : base(target)
        {
            this.systemAction = systemAction;
            this.onEndTurnRequested = onEndTurnRequested;
        }

        protected override void Execute(float multiplier = 1.0f) 
        { 
            if (systemAction == EffectType.EndTurnInstantly)
            {
                onEndTurnRequested?.Invoke();
            }
        }
    }    
    
    // 실행 시점의 상태로 피해량을 계산하는 값의 종류
    public enum DynamicValueType {
        CasterShield,          // 시전자의 현재 보호막 (붕괴)
        SpellsCastOfProperty,  // 이번 게임에 사용한 특정 속성 주문 수 (용오름)
    }

    // [10] 동적 피해 커맨드: 생성 시점이 아닌 실행 시점의 상태로 피해량을 계산
    public class DynamicDamageCommand : EffectCommand {
        public override CommandPriority Priority => CommandPriority.DamageAndHeal;
        public override VFXType MyVFXType => VFXType.Damage;
        private DynamicValueType valueType;
        private float ratio; // 예: 30%면 0.3f, 주문 수 당 2면 2f
        private Property property;

        public DynamicDamageCommand(PlayerModel target, DynamicValueType valueType, float ratio, Property property = Property.None) : base(target) {
            this.valueType = valueType;
            this.ratio = ratio;
            this.property = property;
        }

        protected override void Execute(float multiplier = 1.0f) {
            PlayerModel caster = Source ?? target;
            int baseValue = 0;
            
            // 실행되는 순간의 시전자 상태를 읽어와서 계산
            switch (valueType) {
                case DynamicValueType.CasterShield:
                    baseValue = caster.Shield.Value;
                    break;
                case DynamicValueType.SpellsCastOfProperty:
                    baseValue = caster.GetSpellsCastCount(property);
                    break;
            }

            int amount = Mathf.RoundToInt(baseValue * ratio * multiplier);
            if (amount > 0) target.TakeDamage(amount, DamageType.Direct, Source);
        }
    }

    // [11] 시전자의 보호막을 모두 소모하여 (소모량 × ratio) 만큼 대상에게 피해 (황폐)
    public class ConsumeShieldForDamageCommand : EffectCommand
    {
        public override CommandPriority Priority => CommandPriority.DamageAndHeal;
        public override VFXType MyVFXType => VFXType.Damage;
        private float ratio;

        public ConsumeShieldForDamageCommand(PlayerModel target, float ratio) : base(target)
        {
            this.ratio = ratio;
        }

        protected override void Execute(float multiplier = 1.0f)
        {
            if (Source == null) return;
            int consumed = Source.ConsumeAllShield();
            int amount = Mathf.RoundToInt(consumed * ratio * multiplier);
            if (amount > 0) target.TakeDamage(amount, DamageType.Direct, Source);
        }
    }

    // 기존 상태이상에 대한 조작 방식
    public enum StatusActionType {
        ExtendDuration, // 지속시간 연장
        TriggerOnce,    // 스택 소모 없이 1회 강제 발동
        DoubleStacks    // 현재 스택 2배
    }

    // [12] 상태이상 조작 커맨드 (지속시간 연장, 강제 발동, 스택 증폭)
    public class ManipulateStatusCommand : EffectCommand {
        public override CommandPriority Priority => CommandPriority.StatusDetonate;
        public override VFXType MyVFXType => VFXType.AddStatus;
        public override StatusType RelatedStatus => status;
        private StatusType status;
        private StatusActionType actionType;
        private int value;

        public ManipulateStatusCommand(PlayerModel target, StatusType status, StatusActionType actionType, int value = 0) : base(target) {
            this.status = status;
            this.actionType = actionType;
            this.value = value;
        }

        protected override void Execute(float multiplier = 1.0f) {
            switch(actionType) {
                case StatusActionType.ExtendDuration:
                    target.ExtendStatusDuration(status, value);
                    break;
                case StatusActionType.TriggerOnce:
                    target.TriggerStatusEffect(status);
                    break;
                case StatusActionType.DoubleStacks:
                    target.MultiplyStatusStack(status, 2);
                    break;
            }
        }
    }
}
