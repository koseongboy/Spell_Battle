using Models.TurnModel;

namespace SpellBattle.Core.Rules
{
    public static class PhaseFlow
    {
        /// <summary>
        /// 서버가 자동으로 진행시키는 다음 페이즈. End는 턴 교대 로직이 별도로 처리하므로 null을 반환합니다.
        /// </summary>
        public static GamePhase? GetNextPhase(GamePhase current, bool isAnyPlayerDead)
        {
            switch (current)
            {
                case GamePhase.Mulligan: return GamePhase.Draw;
                case GamePhase.Draw: return GamePhase.Select;
                case GamePhase.Select: return GamePhase.Incantation;
                case GamePhase.Incantation: return GamePhase.Battle;
                case GamePhase.Battle: return isAnyPlayerDead ? GamePhase.EndGame : GamePhase.Select;
                case GamePhase.End: return null;
                default: return GamePhase.Select;
            }
        }

        /// <summary>
        /// 턴 플레이어가 클라이언트에서 직접 요청할 수 있는 전환인지 여부
        /// </summary>
        public static bool IsClientRequestAllowed(GamePhase current, GamePhase target)
        {
            return current == GamePhase.Select &&
                   (target == GamePhase.Incantation || target == GamePhase.End);
        }
    }
}
