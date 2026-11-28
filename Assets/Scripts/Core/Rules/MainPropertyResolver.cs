using System.Collections.Generic;
using Cards.CardUIDatas;

namespace SpellBattle.Core.Rules
{
    public static class MainPropertyResolver
    {
        /// <summary>
        /// 주문의 메인 속성을 결정합니다.
        /// 강제 속성이 있으면 그것을, 없으면 최빈 속성을 반환하며 동률일 경우 먼저 영창된 카드의 속성이 우선합니다.
        /// </summary>
        public static Property Resolve(IReadOnlyList<Property> history, Property? forced = null)
        {
            if (forced.HasValue) return forced.Value;
            if (history == null || history.Count == 0) return Property.None;

            var counts = new Dictionary<Property, int>();
            foreach (var prop in history)
            {
                counts.TryGetValue(prop, out int count);
                counts[prop] = count + 1;
            }

            Property mostFrequent = Property.None;
            int maxCount = 0;
            foreach (var prop in history)
            {
                if (counts[prop] > maxCount)
                {
                    mostFrequent = prop;
                    maxCount = counts[prop];
                }
            }
            return mostFrequent;
        }
    }
}
