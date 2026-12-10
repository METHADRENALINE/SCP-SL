using System;
using System.Collections.Generic;
using HarmonyLib;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using Methadrenaline.Server.Core;
using UnityEngine;
using VoiceChat.Codec;
using VoiceChat.Codec.Enums;
using VoiceChat.Networking;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.Server;

internal sealed class VoicePacketProcessor(
    string effectName,
    Func<Player, bool> applies,
    Func<(Action<float[], int> Process, Action Reset)> createEffect,
    Action<Player>? onAudible = null) : IDisposable
{
    private readonly Dictionary<uint, Stream> streams = new();
    private readonly Dictionary<uint, float> retryAfter = new();
    internal int StreamCount => streams.Count;

    internal void Process(PlayerSendingVoiceMessageEventArgs ev)
    {
        var player = ev.Player;
        if (!ev.IsAllowed || player == null) return;
        if (!player.IsAlive || !applies(player)) { Forget(player.NetworkId); return; }
        ref VoiceMessage message = ref ev.Message;
        // Never reinterpret another plugin's replacement speaker or null packet.
        if (message.SpeakerNull || message.Speaker != player.ReferenceHub || message.Data == null ||
            message.DataLength <= 0 || message.DataLength > 512 || message.DataLength > message.Data.Length) return;
        uint id = player.NetworkId;
        float now = Time.realtimeSinceStartup;
        if (retryAfter.TryGetValue(id, out float retry) && now < retry) return;
        try
        {
            if (streams.TryGetValue(id, out var stream) && stream.Life != player.LifeId)
            { Forget(id); stream = null; }
            if (stream == null) streams.Add(id, stream = new Stream(player.LifeId, createEffect()));
            if (stream.Transform(ref message, now, onAudible != null) && !player.IsMuted) onAudible?.Invoke(player);
        }
        catch (Exception error)
        {
            // Leave the original packet intact if the codec fails. Back off so
            // a malformed stream cannot flood the log or interrupt voice chat.
            Forget(id);
            retryAfter[id] = now + 10;
            Logger.Warn($"[METHADRENALINE] {effectName} voice processing suspended for 10s: {error.GetType().Name}");
        }
    }

    internal void Forget(uint id)
    {
        if (streams.TryGetValue(id, out var stream)) { streams.Remove(id); stream.Dispose(); }
        retryAfter.Remove(id);
    }
    internal void Reset()
    {
        foreach (var stream in streams.Values) stream.Dispose();
        streams.Clear();
        retryAfter.Clear();
    }
    public void Dispose() => Reset();

    private sealed class Stream : IDisposable
    {
        private readonly OpusDecoder decoder = new();
        private readonly OpusEncoder encoder;
        private readonly (Action<float[], int> Process, Action Reset) effect;
        private readonly float[] samples = new float[480];
        private readonly byte[] encoded = new byte[512];
        private float lastPacket = float.NegativeInfinity;
        private bool disposed;
        internal int Life { get; }
        internal Stream(int life, (Action<float[], int> Process, Action Reset) effect)
        {
            Life = life;
            this.effect = effect;
            try { encoder = new OpusEncoder(OpusApplicationType.Voip); }
            catch { decoder.Dispose(); throw; }
        }

        internal bool Transform(ref VoiceMessage message, float now, bool checkVolume)
        {
            int count = decoder.Decode(message.Data, message.DataLength, samples);
            // Stock clients produce 480-sample packets. Opus also supports the
            // shorter 120/240 frames; larger frames exceed the native buffer.
            if (count != 120 && count != 240 && count != 480) return false;
            if (now - lastPacket > 0.5f) effect.Reset();
            lastPacket = now;
            bool audible = false;
            if (checkVolume && message.Channel == VoiceChat.VoiceChatChannel.Proximity)
                for (int i = 0; i < count && !audible; i++) audible = Math.Abs(samples[i]) > .012f;
            effect.Process(samples, count);
            int length = encoder.Encode(samples, encoded, count);
            if (length <= 0 || length > encoded.Length) return false;
            // Incoming network buffers may be pooled/shared. Own the outgoing
            // bytes; never modify Talky's source data or a previous packet.
            var output = new byte[length];
            Buffer.BlockCopy(encoded, 0, output, 0, length);
            message.Data = output;
            message.DataLength = length;
            return audible;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            decoder.Dispose();
            encoder.Dispose();
        }
    }
}

// After all sending listeners (including Talky's analysis of the original
// microphone stream), but before native per-listener validation and fanout.
[HarmonyPatch(typeof(PlayerEvents), nameof(PlayerEvents.OnSendingVoiceMessage))]
internal static class CommunityVoicePatch
{
    [HarmonyPostfix]
    private static void Postfix([HarmonyArgument(0)] PlayerSendingVoiceMessageEventArgs e)
    {
        var plugin = ServerPlugin.Instance;
        if (plugin?.HideAndSeek.Active == true) plugin.HideAndSeek.Voice.Process(e);
        else if (plugin?.Modifiers.Symptomatic(e.Player) == true) plugin.Modifiers.Voice.Process(e);
        else plugin?.Paravoz?.Voice.Process(e);
    }
}
