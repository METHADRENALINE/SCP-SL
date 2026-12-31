using System;

namespace Methadrenaline.Npcs;

internal struct ShyAmbush
{
    private float experience, nextCheck, until, limit, lastCue;
    internal bool Holding => until > 0;
    internal bool Ready(float now) => now >= nextCheck && !Holding;

    internal bool Choose(float now, bool heard, bool recovering, bool busyDoor, float intelligence,
        float caution, float boldness, float roll)
    {
        if (!Ready(now)) return false;
        float patience = (intelligence + caution + 1f - boldness) / 3f;
        nextCheck = now + 4f + 5f * (1f - patience);
        float chance = .04f + .22f * patience + experience +
            (heard ? .28f : 0f) + (recovering ? .29f : 0f) + (busyDoor ? .17f : 0f);
        return roll < Math.Min(.91f, Math.Max(.04f, chance));
    }

    internal float Hold(float now, float cue, float patience, float roll, bool expectContact)
    {
        lastCue = cue;
        float duration = .9f + 2.8f * roll;
        if (roll > .68f - .29f * patience)
            duration += 4f + 13f * patience * roll;
        if (expectContact && roll > .98f - .16f * patience)
            duration += 10f + 35f * patience * roll;
        if (!expectContact) duration = Math.Min(duration, 5f + 5f * patience);
        until = now + duration;
        limit = now + 32f + 66f * patience;
        return duration;
    }

    internal bool Wait(float now, float cue, float caution)
    {
        if (!Holding || now >= until) return false;
        if (cue > lastCue && cue > now)
        {
            lastCue = cue;
            until = Math.Min(limit, Math.Max(until, cue + 1.5f + 5f * caution));
        }
        return true;
    }

    internal void Leave(float now, bool contact, bool expired)
    {
        if (Holding && (contact || expired))
            experience = Math.Max(-.12f, Math.Min(.16f, experience + (contact ? .08f : -.035f)));
        nextCheck = Math.Max(nextCheck, now + (contact ? 4f : 9f));
        until = 0;
    }
}
