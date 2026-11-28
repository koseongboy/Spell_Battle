using System.Collections.Generic;

namespace Models.CardModels
{
    // 덱 편집 UI와 서버 검증이 공유하는 덱 규칙
    public static class DeckRules
    {
        public const int MaxDeckSize = 45;
        public const int MaxSameCard = 3;

        /// <summary>
        /// 규칙을 위반하는 카드를 걸러낸 덱을 반환합니다. (존재하지 않는 카드, 동일 카드 초과, 덱 크기 초과)
        /// </summary>
        /// <param name="cardExists">카드 ID 존재 여부 판정 함수. null이면 존재 여부 검사를 생략합니다.</param>
        public static List<int> Sanitize(IEnumerable<int> deckIds, System.Func<int, bool> cardExists, out int removedCount)
        {
            var result = new List<int>();
            var copies = new Dictionary<int, int>();
            removedCount = 0;
            if (deckIds == null) return result;

            foreach (int id in deckIds)
            {
                copies.TryGetValue(id, out int count);
                bool valid = result.Count < MaxDeckSize
                             && count < MaxSameCard
                             && (cardExists == null || cardExists(id));
                if (!valid)
                {
                    removedCount++;
                    continue;
                }

                copies[id] = count + 1;
                result.Add(id);
            }

            return result;
        }
    }
}
