namespace Methadrenaline.Server.Core;

internal static class FortuneSpeech
{
    internal const int LostPlayer = 1, NoExit = 2, AtEvacuation = 3, UpgradeCard = 4,
        NeedEscort = 5, RouteBlocked = 6, NeedGateCard = 7, NeedCheckpointCard = 8, LiftInMotion = 9;
    internal const int ThreatInZone = 15, ThreatHere = 16, ThreatNearby = 17, ThreatNearPass = 18, ThreatNearCard = 19,
        Evacuation = 20, FollowRoad = 21, FindCard = 22, AboveYou = 23, PickUpAbove = 24, BelowYou = 25,
        PickUpBelow = 26, InLocker = 27, Here = 28, PickUp = 29, FreeSpace = 30, PressButton = 31, Destination = 32,
        UsePass = 33, ThenLift = 34, OpenPassage = 35, ContinueToLift = 36, EnterLift = 37, CallLift = 38,
        Doorway = 39, Sign = 40, OpenHall = 41, TeslaWarning = 42, NextRoom = 43;
    internal const int Ahead = 44, Right = 45, Left = 46, Behind = 47, DirectionWithinSentenceOffset = 4;
    internal const int UpperFloor = 52, LowerFloor = 53, SurfaceStop = 54, LightStop = 55, HeavyStop = 56,
        EntranceStop = 57, FacilityStop = 58;
    internal const int Pass = 59, ZoneManager = 60, Scientist = 61, FacilityManager = 62, O5 = 63,
        Mtf = 64, Keycard = 65, CardAfterFindOffset = 7;
    internal const int DigitZero = 73, LetterA = 83, Hash = 109, Sign914 = 110, Scp049 = 111, Zombie = 112,
        Scp079 = 113, Scp096 = 114, Scp106 = 115, Scp173 = 116, Scp939 = 117, Scp3114 = 118, Paravoz = 119,
        Scp1507 = 120, Scp1507Alpha = 121, Scp1507Zombie = 122, UnknownScp = 123, UnknownRoom = 169;

    internal static int[] DescribePickup(int name, bool inLocker, float height, int direction, bool fullInventory)
    {
        if (height >= 1.8f) return new[] { name, AboveYou, fullInventory ? FreeSpace : PickUpAbove };
        if (height <= -2.2f) return new[] { name, BelowYou, fullInventory ? FreeSpace : PickUpBelow };
        return new[] { name, inLocker ? InLocker : Here, direction, fullInventory ? FreeSpace : PickUp };
    }

    internal static int[] ReadSign(int direction, string code)
    {
        if (code == "#914") return new[] { Doorway, direction, Sign, Sign914 };
        var clips = new System.Collections.Generic.List<int>(3 + code.Length) { Doorway, direction, Sign };
        foreach (char symbol in code)
        {
            if (symbol >= '0' && symbol <= '9') clips.Add(DigitZero + symbol - '0');
            else if (symbol >= 'A' && symbol <= 'Z') clips.Add(LetterA + symbol - 'A');
            else if (symbol == '#') clips.Add(Hash);
        }
        return clips.ToArray();
    }
}
