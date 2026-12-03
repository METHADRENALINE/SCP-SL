using System;
using System.Collections.Generic;

namespace Methadrenaline.Server.Core;

internal sealed class FortuneVoiceRoster
{
    private readonly Dictionary<ushort, FortuneVoiceBank?> coins = new();
    private IReadOnlyList<FortuneVoiceBank> banks = Array.Empty<FortuneVoiceBank>();
    private int next;

    internal int Count => coins.Count;

    internal void StartRound(IReadOnlyList<FortuneVoiceBank> available, Random random)
    {
        coins.Clear();
        banks = available;
        next = banks.Count > 1 ? random.Next(banks.Count) : 0;
    }

    internal void Clear()
    {
        coins.Clear();
        banks = Array.Empty<FortuneVoiceBank>();
        next = 0;
    }

    internal void Add(ushort serial)
    {
        if (coins.ContainsKey(serial)) return;
        coins.Add(serial, banks.Count == 0 ? null : banks[next]);
        if (++next >= banks.Count) next = 0;
    }

    internal bool TryGet(ushort serial, out FortuneVoiceBank? voice) => coins.TryGetValue(serial, out voice);
}
