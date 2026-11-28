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
    /// <summary>
    /// 주문 1회 분량의 데이터 묶음.
    /// - EvalData : AI 평가 서버에 보낼 컨셉/선주문/단어
    /// - Commands : 카드 효과로부터 생성된 EffectCommand 목록 (우선순위 정렬 후 실행)
    /// 메인 속성은 사용한 카드 속성의 최빈값으로 결정되며, 카드 효과의 발동 조건으로 쓰인다.
    /// </summary>
    public class SpellPayload
    {
        public EvaluationRequest EvalData = new EvaluationRequest();
        public List<EffectCommand> Commands = new List<EffectCommand>();
        public List<int> UsedCardIds = new List<int>();

        public List<Property> PropertyHistory = new List<Property>(); // 영창 순서대로 누적된 속성

        public Property MainProperty = Property.None;
        private Property? forcedMainProperty = null; // 설정 시 최빈값 계산보다 우선

        // 효과 해석 전 대기 중인 카드 (CompileSpell에서 일괄 처리)
        private List<PlayableCard> pendingCards = new List<PlayableCard>();
        public void EnqueuePendingCard(PlayableCard card)
        {
            pendingCards.Add(card);
            UsedCardIds.Add(card.Id);
            AddProperty(card.uiData.property, 1);
        }
        
        /// <summary>
        /// [서버] 주문 확정 시 호출. 메인 속성을 먼저 확정해야 "메인 속성이 X일 때" 같은
        /// 카드 조건을 모든 카드가 동일한 기준으로 판정할 수 있다.
        /// </summary>
        public void CompileSpell(PlayerModel caster, PlayerModel enemy)
        {
            // 0. 속성 집계 자체를 바꾸는 효과(신비, 해일)를 먼저 반영
            foreach (var card in pendingCards)
            {
                card.ApplyPropertyModifiers(this);
            }

            // 1. 대기열에 쌓인 속성들을 바탕으로 현재 주문의 메인 속성 최종 확정
            CalculateMainProperty();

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


        // 카드 효과 해석 중 호출되는 함수들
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
        
        // '신비' 카드: 최빈값 계산을 무시하고 메인 속성을 강제 지정
        public void ForceMainProperty(Property property)
        {
            forcedMainProperty = property;
        }

        public void SetPrefix(string prefix)
        {
            EvalData.RequiredPrefix = prefix;
            AddWord(prefix);
        }
        
        public void SetConcept(string concept) => EvalData.Concept = concept;
        
        
        // 영창 UI 표시용 조회
        public string GetConcept() => EvalData.Concept;
        public string GetPrefix() => EvalData.RequiredPrefix;
        public List<string> GetWords() => EvalData.Words;
        public List<PlayableCard> GetCards() => pendingCards;

        // 메인 속성 결정: 강제 지정 > 최빈값 (동률이면 먼저 영창한 속성)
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

            return EvalData.ToJson();
        }
    }
}