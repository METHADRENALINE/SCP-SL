using System.Collections.Generic;

namespace Methadrenaline.Npcs;

internal sealed class DepartureMemory<T> where T : class
{
    private sealed class Trip
    {
        internal T? Partner, Missing;
        internal object? Exit;
        internal float Left, Seen, ReturningUntil, Returned, Previous, ReportAfter;
    }

    private readonly Dictionary<T, Trip> trips = new();

    internal void Forget(T subject) => trips.Remove(subject);
    internal void Clear() => trips.Clear();

    internal void Depart(T subject, T partner, object exit, float now)
    {
        if (!trips.TryGetValue(subject, out var trip)) trips.Add(subject, trip = new Trip());
        trip.Partner = partner;
        trip.Exit = exit;
        trip.Left = trip.Seen = now;
        trip.Returned = trip.ReturningUntil = 0;
    }

    private bool SeenSince(T person, float time) =>
        trips.TryGetValue(person, out var trip) && trip.Seen > time;

    internal bool Observe(T subject, object? entrance, bool alone, float now)
    {
        if (!trips.TryGetValue(subject, out var trip)) return false;
        float gap = now - trip.Seen;
        trip.Seen = now;
        var partner = trip.Partner;
        if (partner == null) return false;
        if (now - trip.Left > 90f || SeenSince(partner, trip.Left + 1.8f))
        {
            trip.Partner = null;
            return false;
        }
        if (trip.Returned == 0)
        {
            if (gap >= 4f) trip.ReturningUntil = now + 2.5f;
            if (now > trip.ReturningUntil || entrance == null) return false;
            if (alone && entrance == trip.Exit) trip.Returned = now;
            else trip.Partner = null;
            return false;
        }
        if (!alone || gap > 1.5f)
        {
            trip.Partner = null;
            return false;
        }
        if (now - trip.Returned < 1f) return false;
        trip.Partner = null;
        bool repeated = trip.Missing != null && trip.Missing != partner &&
            now - trip.Previous <= 180f && !SeenSince(trip.Missing, trip.Previous);
        trip.Missing = partner;
        trip.Previous = now;
        if (!repeated || now < trip.ReportAfter) return false;
        trip.ReportAfter = now + 45f;
        return true;
    }
}
