namespace Cards.CardUIDatas
{
    public enum Property
    {
        None, //이거에 대해선 아무런 UI적 조치 하지 말 것. (혹은 설정 안한 오류임을 티를 마구 내면 더 좋음)
        Attack,
        Deffense,
        Heal,
        Chain,
        Fire,
        Water,
        Ground,
        Thunder,
        Wind,
        Ice,
        Void,
        Vision,
        Life,
    }
}

namespace Cards.PlayableCards
{
    public enum CardKeyword {
        None = 0,
        Ignite,      // 발화
        Riverbend,   // 강굽이
        Freeze,      // 빙결
        Prophecy,    // 예언
        Condense,    // 응축
        Reflect,      // 반사
        Expose,     // 방출
        Wet,        // 젖음 (water)
        Stun,       // 스턴 (1턴 쉬기)
        Smash,      // 깨뜨림 (빙결 3스택)
        Critical,       // 치명타
        OverCharge,      // 과충전
        Drain,       // 생명력 흡수
        Ultimate        // 궁극기
    }
}

namespace Models.TurnModel
{
    public enum GamePhase
    {
        Wait,          // 0. 양측 플레이어 접속, 덱 제출 및 레디 대기
        Mulligan,      // 1. 선후공 결정 후 초기 손패 교체 (게임 중 1회만 발생)
        Draw,          // 2. 턴 시작, 덱에서 카드 뽑기
        Select,        // 3. 사용할 카드를 고르는 단계
        Incantation,   // 4. 스페이스바를 눌러 마법을 영창(마이크/타이핑)하는 단계
        Battle,        // 5. 서버가 영창을 평가하고 효과 및 데미지를 집행하는 단계
        End,            // 6. 턴 종료 처리 및 상대방에게 턴 넘기기
        EndGame         // 7. 게임 종료
    }
}

namespace Models.PlayerModels
{
    // 데미지의 출처를 명시
    public enum DamageType {
        Direct, // 일반 타격
        Ignite, // 발화로 인한 도트 데미지
        Reflect // 반사 데미지
    }

    // 기획서에 명시된 상태이상 종류들
    // ⚠️ 카드 에셋에 정수값으로 직렬화되므로 새 항목은 반드시 맨 뒤에 추가해야 합니다.
    public enum StatusType {
        None,
        Ignite, // 발화 (불 - 도트뎀)
        Freeze, // 빙결 (얼음 - 마나 감소 및 스택 폭발)
        Prophecy, // 예언 (공허 - 공격력 강화 스택)
        ArcaneStack, // 응축 (비전 - 터뜨려서 데미지 증가)
        Shield, // 보호막


        // --- 아래부터 새롭게 추가된 수치 변조용(Modifier) 상태이상 ---
        IgniteDamageMultiplier, // 발화 데미지 배수 (분출, 확산용 / 스택=배수)
        DamageReduction, // 받는 데미지 감소 (암주, 신념용 / 스택=감소율%)
        DamageReduction_Turn, // 턴 단위 데미지 감소 (Duration = 턴 수)
        DamageReduction_Hit, // 공격 단위 데미지 감소 (Duration = 남은 횟수)
        ShieldGainBoost, // 보호막 획득량 증가 (대지모신용 / 스택=증가율%)
        StatusApplyMultiplier, // 상태이상 부여량 증가 (설옥, 무류용 / 스택=배수)
        DamageReflect, // 반사 (금강, 환각용 / 스택=반사율%)
        DamageMultiplier, // 주는 피해 증가 (암계, 황천, 금령, 연수, 종말 / 스택=증가율%)
        Lifesteal // 생명력 흡수 (원초, 영령 / 스택=준 피해 대비 회복률%)
    }
}

namespace Cards.EffectInfos
{
    // 1. 발동 조건
    public enum ConditionType {
        None,
        PrevPropertyMatch,    
        CurrentPropertyMatch, 
        TargetHasStatus,      
        TargetHPBelow,        
        CasterHPBelow,        // 시전자 체력이 특정 수치 이하 (예: 지핵 카드의 "내 체력이 10 이하일 때")
        CasterShieldAbove,    
        ProphecyAbove,        
        IsComboAttack         
    }
    
    // 2. 대상 지정
    public enum TargetType {
        None,
        Self,           
        Enemy,          
        All,            
        SelfDeck,       
        EnemyDeck,
        SelfHand,
        EnemyHand,
        SelfGraveyard
    }
    
    // 3. 효과 종류
    // ⚠️ 카드 에셋에 정수값으로 직렬화되므로 중간 삽입/순서 변경 금지. 새 항목은 맨 뒤에 추가하세요.
    public enum EffectType {
        None,
        // 데미지 및 회복
        Damage, DamageByShieldPercentage, DamageByConsumedStatus, DamageByPlayedPropertyAmount,
        Heal, HealByDamageTakenThisTurn, 
        
        // 보호막
        GainShield, MultiplyShieldGainAmount, ConsumeShieldForDamage,
        
        // 상태 이상 제어 
        AddStatus, RemoveStatus, ModifyStatusDuration, TriggerStatusInstantly, 
        MultiplyStatusDamage, MultiplyStatusTickCount, ConsumeStatusForDamage, AddStatusToNextAttack,
        
        // 카드 조작
        DrawCard, DiscardRandom, DiscardSpecificPosition, ShuffleSpecificCardToDeck,
        ShuffleSelfToDeck, ShuffleGraveToDeck, CopyHandToDeck, StealCardFromHand, DestroyAllHand,
        
        // 코스트 및 마나 제어
        ModifySpellCost, ModifyNextDrawCost, GainMana, RestrictNextTurnMana, ConsumeAllManaForStatus,
        
        // 속성 조작
        ChangeCurrentSpellProperty, AddPropertyCountToSpell,
        
        // 유틸리티 및 특수 룰
        EndTurnInstantly, ApplyDamageReflection, ApplyLifesteal, IncreaseNextDamage
    }
}
