using Models.TurnModel;

namespace SpellBattle.Core.Rules
{
    // 서버가 주문 제출을 받았을 때 판정에 필요한 사실들
    public struct SpellSubmission
    {
        public bool IsResolvingAnotherSpell;
        public bool IsSendersTurn;
        public GamePhase Phase;
        public bool CasterFound;
        public int CardCount;
        public bool AllCardsInHand;
        public bool AllCardsExist;
        public int TotalCost;
        public int CasterMana;
    }

    public static class SpellSubmissionRules
    {
        /// <summary>제출을 거부해야 하면 사유를, 허용되면 null을 반환합니다.</summary>
        public static string GetRejectReason(SpellSubmission s)
        {
            if (s.IsResolvingAnotherSpell) return "이미 다른 주문을 처리 중입니다.";
            if (!s.IsSendersTurn) return "자신의 턴이 아닙니다.";
            if (s.Phase != GamePhase.Incantation) return "영창 단계가 아닙니다.";
            if (!s.CasterFound) return "플레이어를 찾을 수 없습니다.";
            if (s.CardCount <= 0 || s.CardCount > BattleConstants.MaxCardsPerSpell) return "잘못된 카드 구성입니다.";
            if (!s.AllCardsInHand) return "손패에 없는 카드가 포함되어 있습니다.";
            if (!s.AllCardsExist) return "존재하지 않는 카드입니다.";
            if (s.CasterMana < s.TotalCost) return "마나가 부족합니다!";
            return null;
        }
    }
}
