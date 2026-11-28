using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Models.EffectCommands;
using Models.EvaluationRequests;
using Models.PlayerModels;
using Cards.CardUIDatas;
using Cards.EffectInfos;
using Cards.PlayableCards;
using Newtonsoft.Json;
using SpellBattle.Core.Rules;

namespace Models.SpellPayloads
{
    public class SpellPayload
    {
        public EvaluationRequest EvalData = new EvaluationRequest();
        public List<EffectCommand> Commands = new List<EffectCommand>();
        public List<int> UsedCardIds = new List<int>();

        public List<Property> PropertyHistory = new List<Property>();
        
        public Property MainProperty = Property.None;
        private Property? forcedMainProperty = null;

        // 영창 중인 카드들을 보관할 대기열
        private List<PlayableCard> pendingCards = new List<PlayableCard>();
        public void EnqueuePendingCard(PlayableCard card)
        {
            pendingCards.Add(card);
            UsedCardIds.Add(card.Id);
            AddProperty(card.uiData.property, 1);
        }
        
        // 영창 종료 시 턴 매니저가 호출할 핵심 메서드
        public void CompileSpell(PlayerModel caster, PlayerModel enemy)
        {
            // 0. 속성 집계 자체를 바꾸는 효과(신비, 해일)를 먼저 반영
            foreach (var card in pendingCards)
            {
                card.ApplyPropertyModifiers(this);
            }

            // 1. 대기열에 쌓인 속성들을 바탕으로 현재 주문의 메인 속성 최종 확정
            CalculateMainProperty();

            // 2. 확정된 메인 속성(MainProperty)을 기준으로 각 카드의 조건 및 효과 해석
            foreach (var card in pendingCards)
            {
                card.ApplyCardEffects(this, caster, enemy);
            }
            
            // List.Sort는 불안정 정렬이라 같은 우선순위끼리 순서가 섞일 수 있으므로, 추가 순서를 2차 키로 사용
            Commands = Commands
                .Select((cmd, index) => (cmd, index))
                .OrderBy(pair => pair.cmd.Priority)
                .ThenBy(pair => pair.index)
                .Select(pair => pair.cmd)
                .ToList();
        }
        
        
        // 카드가 호출할 함수들
        public void AddWord(string word) => EvalData.Words.Add(word);
        public void AddCommand(EffectCommand cmd) => Commands.Add(cmd);

        // 주문 효과 실행 중 '턴 즉시 종료'가 요청되었는지 (대폭발, 낙원)
        public bool EndTurnRequested { get; private set; }
        public void RequestEndTurn() => EndTurnRequested = true;

        // 사용 후 무덤 대신 덱으로 돌아가는 카드 (침잠, 설원, 사역마)
        private readonly List<int> returnedToDeckCardIds = new List<int>();
        public void MarkReturnedToDeck(int cardId) => returnedToDeckCardIds.Add(cardId);
        public bool TryConsumeReturnedToDeck(int cardId) => returnedToDeckCardIds.Remove(cardId);

        // 한 번에 여러 개의 속성을 스택에 넣을 수 있도록 count 매개변수 추가
        public void AddProperty(Property property, int count = 1)
        {
            if (property == Property.None) return;
            
            for (int i = 0; i < count; i++)
            {
                PropertyHistory.Add(property);
            }
        }
        
        // '신비' 카드 대응: 최빈값 계산을 무시하고 메인 속성을 강제 설정
        public void ForceMainProperty(Property property)
        {
            forcedMainProperty = property;
        }
                
        // 턴 매니저가 호출할 코드
        public void SetPrefix(string prefix)
        {
            EvalData.RequiredPrefix = prefix;
            AddWord(prefix);
        }
        
        public void SetConcept(string concept) => EvalData.Concept = concept;
        
        
        // 김명준이 추가
        public string GetConcept() => EvalData.Concept;
        public string GetPrefix() => EvalData.RequiredPrefix;
        public List<string> GetWords() => EvalData.Words;
        public List<PlayableCard> GetCards() => pendingCards;

        // 영창 종료 후
        public void CalculateMainProperty()
        {
            MainProperty = MainPropertyResolver.Resolve(PropertyHistory, forcedMainProperty);
        }

        public string ToJson(string audioFilePath = null)
        {
            if (!string.IsNullOrEmpty(audioFilePath) && File.Exists(audioFilePath))
            {
                byte[] audioBytes = File.ReadAllBytes(audioFilePath);
                EvalData.AudioBase64 = Convert.ToBase64String(audioBytes);
            }

            // EvaluationRequest 쪽에 ToJson()이 구현되어 있다고 가정
            return EvalData.ToJson();
        }
    }
}