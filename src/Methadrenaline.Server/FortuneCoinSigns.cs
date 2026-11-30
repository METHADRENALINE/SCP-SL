using System.Collections.Generic;
using LabApi.Features.Wrappers;
using MapGeneration;
using UnityEngine;

namespace Methadrenaline.Server;

internal static class FortuneCoinSigns
{
    internal static Dictionary<RoomIdentifier, string> Read()
    {
        var signs = new Dictionary<RoomIdentifier, string>();
        foreach (var label in LCZ_Label.AllLabels)
        {
            if (!label || !label.chRend || !label.numRend) continue;
            var marker = label.transform;
            var target = Room.GetRoomAtPosition(marker.position + marker.forward * 8);
            if (target?.Zone != FacilityZone.LightContainment || signs.ContainsKey(target.Base)) continue;
            string? code = Code(label.chRend.sharedMaterial?.name, label.numRend.sharedMaterial?.name);
            if (code != null) signs.Add(target.Base, code);
        }
        return signs;
    }

    internal static string? Code(string? symbol, string? number)
    {
        if (symbol == "#914") return "#914";
        if (string.IsNullOrEmpty(number)) return null;
        string? prefix = symbol switch
        {
            "Straight" => "HS",
            "CurvedHallway" => "HC",
            "Intersection3" => "IT",
            "Intersection4" => "IX",
            "ClassD" => "CD",
            "TestChamber" => "TC",
            "Airlock" => "AL",
            "Vent" => "VT",
            "##" => "##",
            "WC" => "WC",
            "#173" => "PT",
            "Cafe" => "PC",
            "Checkpoint" => "EX",
            "#372" => "GR",
            _ => null
        };
        return prefix == null ? null : prefix + number;
    }
}
