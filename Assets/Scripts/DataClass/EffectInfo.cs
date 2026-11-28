using System;
using Cards.CardUIDatas;
using Models.PlayerModels;
using UnityEngine;

namespace Cards.EffectInfos {
    [Serializable]
    public class EffectInfo {
        [Header("효과 기본 설정")]
        public EffectType effectType;
        public TargetType targetType;

        [Header("효과 세부 수치")]
        public int value1;                 
        public int value2;                 
        public StatusType statusType;      
        public Property targetProperty;    
        public string specificCardId;      
        
        // 🌟 추가됨: 증감 연산(+/-)이 아니라 특정 값으로 아예 고정할 때 사용하는 플래그 
        // (예: isAbsoluteValue = true, value1 = 0 이면 "코스트가 0이 됩니다"로 해석)
        public bool isAbsoluteValue;       

        [Header("조건 설정 (선택)")]
        public ConditionType condition;
        public Property conditionProperty; 
        public StatusType conditionStatus; 
        public int conditionThreshold;     

        [Header("조건 달성 시 수치 오버라이드 (선택)")]
        public bool useConditionalValues;
        public int conditionalValue1;
        public int conditionalValue2;
        public EffectType conditionalEffectType; 
    }
}