namespace DefaultNamespace
{
    // UILoader에 넘기는 UI 키(= Addressables 주소)를 한 곳에서 관리합니다.
    // 상수 이름은 주소와 동일하게 유지하세요.
    public static class UIKeys
    {
        // FullScreen
        public const string Login_FullScreen = "Login_FullScreen";
        public const string Ingame_FullScreen = "Ingame_FullScreen";
        public const string Mulligan_FullScreen = "Mulligan_FullScreen";
        public const string Spell_FullScreen = "Spell_FullScreen";
        public const string SpellResult_FullScreen = "SpellResult_FullScreen";
        public const string SpellActive_FullScreen = "SpellActive_FullScreen";

        // Top
        public const string MyTurn_Top = "MyTurn_Top";
        public const string EnemyTurn_Top = "EnemyTurn_Top";
        public const string GameEnd_Top = "GameEnd_Top";

        // Popup
        public const string Confirm_Popup = "Confirm_Popup";
        public const string Option_Lobby_Popup = "Option_Lobby_Popup";
        public const string Option_Ingame_Popup = "Option_Ingame_Popup";
        public const string CardDetail_Popup = "CardDetail_Popup";
        public const string CardDetailInGame_Popup = "CardDetailInGame_Popup";
        public const string StatusDetail_Popup = "StatusDetail_Popup";

        // Friend
        public const string Friend_MainWindow = "Friend_MainWindow";
        public const string Friend_DetailWindow = "Friend_DetailWindow";
        public const string Friend_SearchWindow = "Friend_SearchWindow";
        public const string Friend_RequestWindow = "Friend_RequestWindow";

        // Common
        public const string LeftUpper_Common = "LeftUpper_Common";
        public const string Loading_Common = "Loading_Common";
        public const string RedAlert_Common = "RedAlert_Common";
        public const string BlackAlert_Common = "BlackAlert_Common";

        // 전투 중 화면을 가리는 UI 전체 (전투 종료/연결 끊김 시 일괄 정리용)
        public static readonly string[] BattleScreens =
        {
            Ingame_FullScreen, MyTurn_Top, EnemyTurn_Top, Spell_FullScreen,
            SpellResult_FullScreen, Mulligan_FullScreen, SpellActive_FullScreen,
        };
    }
}
