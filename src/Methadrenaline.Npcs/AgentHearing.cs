using CustomPlayerEffects;
using LabApi.Features.Wrappers;
using PlayerRoles;
using PlayerRoles.PlayableScps.Scp939;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private struct SoundMemory
    {
        internal float Practice, LessonAt, Roll, Tactic, RollUntil, ListenAt;
    }

    private readonly SoundMemory[] footsteps = new SoundMemory[(int)Footfall.Dog + 1];
    private DogCaution dogCaution;
    private float dogAlertUntil, noiseRetreatUntil, readyUntil;
    private Vector3 noiseThreat;
    private Footfall retreatFrom;

    internal float AudibleRange(float radius) => HearingRules.Range(radius, profile.Hearing) *
        (Player.GetEffect<Deafened>()?.IsEnabled == true ? .22f : 1f);

    private Footfall Recognize(Footfall sound, float now, bool seen, float fraction, bool muffled)
    {
        if (sound == Footfall.Unknown || !Player.IsHuman) return Footfall.Unknown;
        ref var memory = ref footsteps[(int)sound];
        if (seen && now >= memory.LessonAt)
        {
            memory.Practice = Mathf.Min(.2f, memory.Practice + .04f * (1f + profile.Intelligence));
            memory.LessonAt = now + 7f;
        }
        if (now >= memory.RollUntil)
        {
            memory.Roll = (float)random.NextDouble();
            memory.Tactic = (float)random.NextDouble();
            memory.RollUntil = now + profile.Range(1.2f, 2.2f);
        }
        return memory.Roll < HearingRules.Recognition(sound, profile.Recognition, memory.Practice, fraction, muffled)
            ? sound : Footfall.Unknown;
    }

    private void StopAvoidingDog()
    {
        dogCaution = default;
        if (alertUntil == dogAlertUntil) alertUntil = 0;
        if (readyUntil == dogAlertUntil) readyUntil = 0;
        dogAlertUntil = 0;
        if (retreatFrom == Footfall.Dog) noiseRetreatUntil = 0;
    }

    internal void WitnessDogAttack()
    {
        SawLiveDog();
        float now = Time.realtimeSinceStartup;
        dogCaution.Alarm(now);
        NextDecision = now;
    }

    private bool AvoidVisibleDog(Player dog, float now)
    {
        SawLiveDog();
        bool close = (dog.Position - Player.Position).sqrMagnitude <= HearingRules.DogContactSquared;
        bool lunging = dog.RoleBase is Scp939Role role &&
            role.SubroutineModule.TryGetSubroutine<Scp939LungeAbility>(out var lunge) &&
            lunge.State == Scp939LungeState.Triggered;
        if (close || lunging || visibleEnemy == dog) dogCaution.Alarm(now);
        return ChooseQuiet(now);
    }

    private bool ChooseQuiet(float now)
    {
        if (DogTerminated || dogCaution.Threatened(now) || visibleEnemy != null || evacuating ||
            hitReaction.Active(now) || Cries.Fleeing(now) || now < noiseRetreatUntil) return false;
        if (dogCaution.Decided(now)) return dogCaution.Quiet(now);
        return dogCaution.Consider(now, FindGun() != null, profile.SelfPreservation,
            profile.Intelligence, profile.Boldness, (float)random.NextDouble(), profile.Range(3.2f, 6.5f));
    }

    private bool MoveQuietly(float now) => dogCaution.Quiet(now) && !evacuating &&
        !grenadePrimed && !Cries.Fleeing(now) && visibleEnemy == null && !hitReaction.Active(now) &&
        now >= rushTeslaUntil && now >= noiseRetreatUntil && trailJump <= 0 && airbornePath == null;

    private SoundResponse ReactToSound(Footfall sound, float distance, float now)
    {
        if (sound == Footfall.Unknown) return SoundResponse.Listen;
        if (sound == Footfall.Dog)
        {
            if (DogTerminated) return SoundResponse.Ignore;
            if (ChooseQuiet(now)) return SoundResponse.Sneak;
            if (distance <= HearingRules.DogContact && FindGun() == null) return SoundResponse.Retreat;
            return SoundResponse.Ready;
        }
        return HearingRules.Respond(sound, FindGun() != null, Player.Team is Team.ChaosInsurgency or Team.ClassD,
            distance, profile.SelfPreservation, profile.Boldness, profile.Curiosity, footsteps[(int)sound].Tactic);
    }
}
