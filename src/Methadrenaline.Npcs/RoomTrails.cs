using static Methadrenaline.Npcs.Landmark;

namespace Methadrenaline.Npcs;

internal static class RoomTrails
{
    internal static readonly RoomTrail Laboratory = new([
        new(-5, 1, -1.65f), new(-.5f, 1, -3.9f), new(1.2f, 1, -5.8f),
        new(3.1f, 1, -4.5f), new(5.2f, 1, -1.4f), new(3.3f, 1, .7f),
        new(1.6f, 1, .1f, Workshop, -.8f, -.6f), new(1.7f, 1, -6.2f, Alcove, 1, 0)
    ], [[0, 1, 2, 3, 4, 5, 6], [2, 7]]);

    internal static readonly RoomTrail Servers = new([
        new(6.5f, 1, 0), new(4.5f, 1, -.8f), new(1.85f, 1, -3.2f),
        new(-1.75f, -1.9f, -5.8f), new(-4.4f, -.45f, -5.1f),
        new(-4.85f, .9f, -2.6f), new(-6.4f, 1, 0), new(.4f, -3.5f, -5.7f),
        new(1.6f, -3.5f, -3.8f), new(4.9f, -3.5f, -3.2f), new(4.9f, -3.5f, 1.15f),
        new(5.4f, -3.5f, 4.9f, Shelf, 1, 0), new(1.45f, -3.5f, .45f),
        new(1.4f, -3.5f, 3.85f), new(2.5f, -3.5f, 5.4f), new(4, -3.5f, 5.6f),
        new(-1.7f, -3.5f, 4.2f, Alcove, -1, 0), new(.45f, 1, .6f),
        new(-2.1f, 1, 3.9f, Alcove, -1, 0), new(1, -3.5f, 2.3f)
    ], [[0, 1, 2], [6, 5, 4, 3, 7, 8, 9, 10, 11], [8, 12, 19, 13, 14, 15, 11],
        [19, 16], [1, 17, 18]], (2, 3));

    internal static readonly RoomTrail Candy = new([
        new(-6.5f, 1, 0), new(-4.1f, 1, .9f), new(-2.8f, 1, 1.8f),
        new(-.55f, 1, 2.8f), new(1.2f, 1, 1.85f, Shelf, -.35f, 1),
        new(-2.55f, 1, -.95f), new(-1.3f, 1, -3), new(1.4f, 1, -3.8f, Alcove, -.25f, -1),
        new(-5.4f, 1, -2.1f, Shelf, -.2f, -1)
    ], [[0, 1, 2, 3, 4], [2, 5, 6, 7], [0, 8], [1, 5]]);

    internal static readonly RoomTrail Greenhouse = new([
        new(-.1f, 1, -.5f), new(-.3f, 1, .95f), new(-1.25f, 1.7f, 3.25f),
        new(-3.9f, 1.7f, 5.1f), new(-1.65f, 1.7f, 5.7f, Alcove, -.6f, .8f),
        new(.15f, 1, -3.1f), new(0, 1, -5.45f, Shelf, 0, -1)
    ], [[0, 1], [2, 3, 4], [0, 5, 6]], (1, 2), (2, 1));

    internal static readonly RoomTrail Glassroom = new([
        new(-6.5f, 1, 0), new(-3.6f, 1, -.2f), new(-1, 1, -2.4f),
        new(-.1f, 1, -4.5f, Shelf, -.8f, -.6f), new(2.6f, 1, -3.8f),
        new(3.7f, 1, -4.8f, Shelf, .35f, -1), new(3.2f, 1, -1.85f),
        new(4.3f, 1, 2.55f, Alcove, 0, 1), new(7.7f, 1, -2),
        new(8.7f, 1, 1.8f), new(8.5f, 1, 5.6f), new(6.9f, 1, 6.4f, Alcove, -1, 0),
        new(1.3f, 1, 6.3f), new(-1.7f, 1, 1.4f)
    ], [[0, 1, 2, 3, 4, 5], [4, 6, 7], [6, 8, 9, 10, 11, 12, 13, 1]]);

    internal static readonly RoomTrail TestChamber = new([
        new(-6.4f, 1, 0), new(-3.8f, 1, .25f), new(-2.85f, 1.95f, 2.1f),
        new(-5, 2.9f, 2.15f), new(-6.8f, 3.55f, 1.95f), new(-6.95f, 4.55f, -.2f),
        new(-6.6f, 5.45f, -2.25f), new(-4.8f, 6.3f, -2.3f), new(-2.8f, 7.1f, -2.15f),
        new(-2.65f, 8.1f, 0), new(-2.95f, 9, 2.25f), new(-5, 10, 2.3f),
        new(-6.75f, 10.75f, 2), new(-6.9f, 11.6f, 0), new(-6.85f, 12.4f, -1.85f),
        new(-5.25f, 12.4f, -2.45f), new(-3.3f, 12.4f, -4.45f, Workshop, -.5f, -1),
        new(-2, 12.4f, -.95f), new(.4f, 12.4f, -.15f, Shelf, .3f, -1),
        new(4.6f, 12.4f, -.35f), new(7.8f, 12.4f, 1.6f), new(8.7f, 12.4f, 7),
        new(9.2f, 12.4f, 12.5f, Alcove, .55f, 1)
    ], [[0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16], [15, 17, 18, 19, 20, 21, 22]]);

    internal static readonly RoomTrail SiloEntrance = new([
        new(-4, .95f, 0), new(-.25f, .95f, .3f), new(.2f, .95f, 2.9f),
        new(2, .95f, 5.4f), new(5, .95f, 5.55f, Alcove, 0, -1),
        new(2.6f, .95f, -5.1f), new(5, .95f, -5.6f, Alcove, 0, 1)
    ], [[0, 1, 2, 3, 4], [1, 5, 6]]);

    internal static readonly RoomTrail Silo = new([
        new(5.2f, -71.45f, 6.7f), new(5, -71.45f, 9.35f), new(7.2f, -71.45f, 9.05f),
        new(10.1f, -72.35f, 9.3f), new(10.45f, -73.3f, 6.1f), new(10.5f, -74.45f, 4.5f),
        new(10.6f, -75.35f, 1.6f, Alcove, -.5f, -.6f), new(15.8f, -75.35f, .5f),
        new(19.8f, -75.35f, 1.25f), new(24.7f, -75.35f, 5.6f), new(28.8f, -75.35f, 7),
        new(32.7f, -75.35f, 6.4f), new(35.9f, -75.35f, 4.2f), new(37.25f, -74.3f, 2),
        new(36.8f, -74.3f, -.85f, Control, -1, .25f), new(35.45f, -75.35f, -4.4f),
        new(33.2f, -75.35f, -6.4f), new(28, -75.35f, -7), new(21.3f, -75.35f, -2),
        new(17.5f, -75.35f, -1.2f), new(14.5f, -75.35f, -3), new(13.55f, -75.35f, -9.1f),
        new(11.45f, -74.05f, -9.8f), new(9.8f, -72.9f, -9.6f), new(7.8f, -71.45f, -9.6f),
        new(5.3f, -71.45f, -9.25f), new(5, -71.45f, -6.7f), new(0, -71.45f, -9.1f),
        new(-2.6f, -71.45f, -2.8f), new(-9.45f, -71.45f, .05f, Shelf, -1, .2f),
        new(-1.4f, -71.45f, 3.5f), new(0, -71.45f, 9.7f)
    ], [[0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26],
        [7, 19], [25, 27, 28, 29, 30, 31, 1]]);

    internal static readonly RoomTrail Surface = new([
        new(29.95f, -8.12f, -33.7f), new(29.6f, -8.12f, -30.25f),
        new(29.6f, -8.12f, -27.5f), new(29.9f, -8.12f, -24.85f, Control, 0, 1)
    ], [[0, 1, 2, 3]]);

    internal static readonly RoomTrail Micro = new([
        new(6, 1, .15f), new(3.85f, 1, 1.2f), new(3.8f, 1, 3.25f),
        new(4.9f, 1, 5.65f), new(3.65f, 1.85f, 6.1f), new(2, 3, 6.2f),
        new(.25f, 4.15f, 6.1f), new(-1.7f, 5.45f, 5.5f), new(-4.15f, 5.5f, 4.55f),
        new(-5.7f, 5.5f, 3.65f), new(-5.6f, 5.5f, .6f), new(.2f, 5.5f, .7f),
        new(3.9f, 5.5f, -.6f, Workshop, -.4f, -.9f), new(-5.6f, 5.5f, -3.35f),
        new(-3.2f, 5.5f, -3.2f, Shelf, .2f, .8f), new(2, 1, -.3f),
        new(-1.55f, 1, -1.7f), new(-2, 1, -3.5f), new(-.9f, 1, -5),
        new(1.2f, 1, -5.4f, Alcove, 0, 1), new(3, 1, -4, Shelf, 1, 0), new(-3.2f, 1, -.6f)
    ], [[0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12], [10, 13, 14],
        [0, 15, 16, 17, 18, 19, 20], [1, 15], [16, 21]]);

    internal static readonly RoomTrail Armory = new([
        new(-1.9f, 1, -.05f), new(1.1f, 1, -.6f, Workshop, .2f, -1),
        new(1.7f, 1, .2f), new(3.1f, 1, 1.5f, Shelf, 1, 0), new(-1, 1, 3, Alcove, .3f, 1)
    ], [[0, 1, 2, 3], [0, 4]]);
}
