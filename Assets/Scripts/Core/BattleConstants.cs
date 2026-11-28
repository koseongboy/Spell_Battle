namespace SpellBattle.Core
{
    // 밸런스/연출 관련 상수를 한 곳에서 관리합니다.
    public static class BattleConstants
    {
        public const int MaxManaGrowthPerTurn = 3;
        public const int FirstPlayerInitialHand = 4;
        public const int SecondPlayerInitialHand = 5;

        public const int MaxCardsPerSpell = 10;
        public const float MinSpellPopupSeconds = 2.0f;
        public const float MaxSpellPopupSeconds = 10.0f;
        public const float DefaultSpellPopupSeconds = 3.5f;
        public const float PostSpellDelaySeconds = 1.5f;

        public const int EvaluationPollAttempts = 20;
    }
}
