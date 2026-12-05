using System;
using System.Collections.Generic;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using MEC;
using Methadrenaline.Server.Core;
using RueI.API;
using RueI.API.Elements;

namespace Methadrenaline.Server;

internal sealed class LobbyLanguageHint(LocalizationService localization) : IDisposable
{
    private static readonly Tag HudTag = new("methadrenaline.lobby.language");
    private readonly Dictionary<ServerLanguage, PositionedHudElement> panels = new();
    private readonly Dictionary<Player, ServerLanguage> viewers = new();
    private CoroutineHandle refresh;
    private bool waiting;

    internal void Enable()
    {
        ServerEvents.WaitingForPlayers += Show;
        ServerEvents.RoundStarted += Hide;
        ServerEvents.RoundRestarted += Hide;
        PlayerEvents.Left += Left;
        if (!Round.IsRoundStarted && !RoundRestarting.RoundRestart.IsRoundRestarting) Show();
    }

    private void Show()
    {
        if (waiting) return;
        waiting = true;
        refresh = Timing.RunCoroutine(Refresh());
    }

    private IEnumerator<float> Refresh()
    {
        while (waiting)
        {
            foreach (var player in EventDirector.Participants)
            {
                var language = localization.Language(player.ReferenceHub);
                if (viewers.TryGetValue(player, out var displayed) && displayed == language) continue;
                if (!panels.TryGetValue(language, out var panel))
                {
                    panel = new PositionedHudElement(620, Text(localization.Catalog, language));
                    panels.Add(language, panel);
                }
                RueDisplay.Get(player).Show(HudTag, panel);
                viewers[player] = language;
            }
            yield return Timing.WaitForSeconds(.35f);
        }
    }

    internal static string Text(LocalizationCatalog catalog, ServerLanguage language) =>
        "<width=32767><margin=0><indent=0><line-indent=0><line-height=0><align=left><font=\"LiberationSans SDF\">" +
        "\n<nobr><pos=42><voffset=0><size=24><color=#FFFFFF><b>" + catalog.Translate("Server language", language) + "</b></color></size></nobr>" +
        "\n<nobr><pos=42><voffset=-34><size=19><color=#E0E0E0>" + catalog.Translate("Esc → Settings", language) + "</color></size></nobr>" +
        "\n<nobr><pos=42><voffset=-60><size=19><color=#E0E0E0>→ Server-Specific</color></size></nobr>" +
        "\n<nobr><pos=42><voffset=-86><size=19><color=#E0E0E0>→ " + catalog.Translate("Localization", language) + "</color></size></nobr>" +
        "\n<nobr><pos=42><voffset=-120><size=14><color=#BBBBBB>English · Українська · Русский</color></size></nobr>" +
        "<voffset=0></font></align></width></margin></indent></line-indent>";

    private void Left(PlayerLeftEventArgs ev) => viewers.Remove(ev.Player);

    private void Hide()
    {
        if (!waiting) return;
        waiting = false;
        Timing.KillCoroutines(refresh);
        foreach (var player in viewers.Keys)
            if (!player.IsDestroyed) RueDisplay.Get(player).Remove(HudTag);
        viewers.Clear();
    }

    public void Dispose()
    {
        ServerEvents.WaitingForPlayers -= Show;
        ServerEvents.RoundStarted -= Hide;
        ServerEvents.RoundRestarted -= Hide;
        PlayerEvents.Left -= Left;
        Hide();
    }
}
