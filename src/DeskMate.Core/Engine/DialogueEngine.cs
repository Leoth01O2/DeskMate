using DeskMate.Core.Models;
using DeskMate.Core.Services;

namespace DeskMate.Core.Engine;

/// <summary>
/// Selects offline contextual dialogue lines in Vietnamese or English while avoiding immediate repeats.
/// </summary>
public sealed class DialogueEngine
{
    private readonly IClock _clock;
    private readonly IRandomSource _random;
    private readonly Dictionary<DialogueCategory, string> _lastLineByCategory = [];

    /// <summary>Initializes a new instance of <see cref="DialogueEngine"/>.</summary>
    public DialogueEngine(IClock clock, IRandomSource random)
    {
        _clock = clock;
        _random = random;
    }

    /// <summary>Gets a context-appropriate line for the active character and language.</summary>
    public string PickLine(CharacterManifest manifest, AppLanguage language, DialogueCategory category, int breakMinutes = 45)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        string langCode = language == AppLanguage.En ? "en" : "vi";
        IReadOnlyList<string> pool = ResolveCharacterPool(manifest, langCode, category);
        if (pool.Count == 0)
        {
            pool = GetDefaultPool(language, category, _clock.LocalNow.Hour, breakMinutes);
        }

        if (pool.Count == 1)
        {
            string only = FormatLine(pool[0], breakMinutes);
            _lastLineByCategory[category] = only;
            return only;
        }

        _lastLineByCategory.TryGetValue(category, out string? previous);
        int chosenIndex = _random.NextInt(0, pool.Count);
        string candidate = FormatLine(pool[chosenIndex], breakMinutes);

        if (string.Equals(candidate, previous, StringComparison.Ordinal))
        {
            chosenIndex = (chosenIndex + 1) % pool.Count;
            candidate = FormatLine(pool[chosenIndex], breakMinutes);
        }

        _lastLineByCategory[category] = candidate;
        return candidate;
    }

    private static string FormatLine(string template, int breakMinutes) =>
        template.Replace("{minutes}", breakMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static IReadOnlyList<string> ResolveCharacterPool(CharacterManifest manifest, string langCode, DialogueCategory category)
    {
        if (!manifest.Dialogues.TryGetValue(langCode, out CharacterDialogueSet? set))
        {
            return [];
        }

        return category switch
        {
            DialogueCategory.Greet => set.Greet,
            DialogueCategory.Click => set.Click,
            DialogueCategory.Pet => set.Pet,
            DialogueCategory.Drag => set.Drag,
            DialogueCategory.Idle => set.Idle,
            DialogueCategory.BreakReminder => set.BreakReminder,
            _ => []
        };
    }

    private static IReadOnlyList<string> GetDefaultPool(AppLanguage language, DialogueCategory category, int hour, int breakMinutes)
    {
        if (language == AppLanguage.En)
        {
            return category switch
            {
                DialogueCategory.Greet => hour switch
                {
                    >= 5 and < 12 => ["Good morning! Let's have a productive day.", "Morning! Coffee ready yet?"],
                    >= 12 and < 18 => ["Good afternoon! Keeping things smooth here.", "Hey! Hope your afternoon is going great."],
                    _ => ["Good evening! Don't forget to rest your eyes.", "Night owl mode activated~"]
                },
                DialogueCategory.Click => ["Yep, I'm right here!", "Need a quick break or just saying hi?", "Hehe, that tickles!"],
                DialogueCategory.Pet => ["Purr~ That feels super relaxing!", "Yay! Energy +10!", "More head pats please~"],
                DialogueCategory.Drag => ["Whoa, flying mode!", "Careful where you drop me~", "Wheee!"],
                DialogueCategory.Idle => ["Everything looks calm and quiet...", "Just vibing on your taskbar.", "Remember to relax your shoulders!"],
                DialogueCategory.BreakReminder => [$"You've focused for {breakMinutes} min! Stand up, stretch, and grab some water."],
                _ => ["Hi!"]
            };
        }

        return category switch
        {
            DialogueCategory.Greet => hour switch
            {
                >= 5 and < 12 => ["Chào buổi sáng! Chúc bạn làm việc thật mượt nhé.", "Sáng rồi! Cố lên nào~"],
                >= 12 and < 18 => ["Chào buổi chiều! Mình vẫn ở đây đồng hành cùng bạn.", "Chiều vui vẻ nha!"],
                _ => ["Chào buổi tối! Nhớ bảo vệ mắt nhé.", "Làm tối nhớ uống đủ nước nha~"]
            },
            DialogueCategory.Click => ["Có mình đây!", "Gọi mình có chuyện gì thế?", "Hihi, nhột đó nha!"],
            DialogueCategory.Pet => ["Thích quá đi mất~", "Xoa đầu nữa đi nào!", "Hồi phục 100% năng lượng!"],
            DialogueCategory.Drag => ["Á á, mình đang bay nè!", "Thả nhẹ tay thôi nha~", "Vùuu!"],
            DialogueCategory.Idle => ["Mọi thứ chạy êm ru luôn~", "Đang chill trên thanh taskbar đây.", "Thả lỏng vai một chút nhé!"],
            DialogueCategory.BreakReminder => [$"Bạn đã tập trung {breakMinutes} phút rồi! Đứng dậy vươn vai và uống ngụm nước nhé."],
            _ => ["Xin chào!"]
        };
    }
}
