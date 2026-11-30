using System;
using System.Collections.Generic;
using Methadrenaline.Server.Core;

namespace Methadrenaline.Server;

internal static class FortuneCoinRoomVoice
{
    private static readonly Dictionary<string, int> Rooms = new(StringComparer.Ordinal)
    {
        ["Class D cells"] = 124,
        ["Computer office PC15"] = 125,
        ["Checkpoint EX-A"] = 126,
        ["Checkpoint EX-B"] = 127,
        ["Restrooms WC00"] = 128,
        ["Light armory"] = 129,
        ["Testing chamber PT00"] = 130,
        ["Glass room GR18"] = 131,
        ["SCP-330 chamber TC01"] = 132,
        ["SCP-914 chamber"] = 133,
        ["Greenhouse VT00"] = 134,
        ["Airlock"] = 135,
        ["Entrance checkpoint"] = 136,
        ["Elevator system A"] = 137,
        ["Elevator system B"] = 138,
        ["Alpha Warhead silo"] = 139,
        ["SCP-049/173 chambers"] = 140,
        ["SCP-079 chamber"] = 141,
        ["SCP-096 chamber"] = 142,
        ["SCP-106 chamber"] = 143,
        ["SCP-939 chamber"] = 144,
        ["Micro H.I.D. armory"] = 145,
        ["Heavy armory"] = 146,
        ["Server room"] = 147,
        ["Tesla gate"] = 148,
        ["Test room"] = 149,
        ["SCP-127 chamber"] = 150,
        ["Acroamatic abatement"] = 151,
        ["Wayside incinerator"] = 152,
        ["Ramp tunnel"] = 153,
        ["Heavy containment checkpoint"] = 154,
        ["Collapsed tunnel"] = 155,
        ["Gate A"] = 156,
        ["Gate B"] = 157,
        ["Red room"] = 158,
        ["Evacuation shelter"] = 159,
        ["Intercom room"] = 160,
        ["Two-story office"] = 161,
        ["Cubical office"] = 162,
        ["Side office"] = 163,
        ["Straight corridor"] = 164,
        ["Corner corridor"] = 165,
        ["T junction"] = 166,
        ["Crossroads"] = 167,
        ["Dead end"] = 168,
        ["Passage"] = FortuneSpeech.UnknownRoom,
        ["Surface"] = 170
    };

    internal static int Clip(string room) => Rooms.TryGetValue(room, out int clip) ? clip : FortuneSpeech.UnknownRoom;
}
