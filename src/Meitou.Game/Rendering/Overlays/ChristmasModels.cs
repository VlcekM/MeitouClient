using System.Numerics;
using static Meitou.Game.Rendering.Overlays.FestiveMesh;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Original low-poly decorations in world units. The same geometry is used on both graphics backends.
/// </summary>
sealed class ChristmasModels
{
    /// <summary>
    /// Fabric, fur, polished brass, leather and steel.
    /// </summary>
    const int Red = 0xeb1835, Wine = 0x891329, White = 0xfff9ef, Gold = 0xffbf35, Black = 0x27212a, Steel = 0xabbccc;

    /// <summary>
    /// Coloured glass around the tree and rooflines.
    /// </summary>
    static readonly int[] Bulbs = [0xff4242, 0xffeb75, 0x51ffab, 0x70cfff, 0xff82ed];

    /// <summary>
    /// Shared builder emptied after each model.
    /// </summary>
    readonly FestiveMesh _mesh = new();

    /// <summary>
    /// Baked props.
    /// </summary>
    internal readonly Surface[] Hat, Beard, Belly, Present, Sleigh, Tree, Snowman, Garland;

    /// <summary>
    /// Append the entire set to the renderer's static mesh buffer.
    /// </summary>
    internal ChristmasModels(List<float> data)
    {
        Hat = _mesh.Bake(data, MakeHat);
        Beard = _mesh.Bake(data, MakeBeard);
        Belly = _mesh.Bake(data, MakeBelly);
        Present = _mesh.Bake(data, () => Gift(Vector3.Zero, Red));
        Sleigh = _mesh.Bake(data, MakeSleigh);
        Tree = _mesh.Bake(data, MakeTree);
        Snowman = _mesh.Bake(data, MakeSnowman);
        Garland = _mesh.Bake(data, MakeGarland);
    }

    /// <summary>
    /// Slouch cap with a scalloped fur band and a pompom.
    /// </summary>
    void MakeHat()
    {
        var brim = new Vector3(0, 1.65f, 0);
        var bend = new Vector3(.35f, 3.35f, 0);
        _mesh.Ring(Red, brim, bend, new(1.48f, 1.65f), 1, .57f);
        _mesh.Ring(Red, bend, new(1.15f, 3.85f, 0), new(1.48f, 1.65f), .57f, .29f);
        _mesh.Ball(Red, new(1.22f, 3.5f, 0), .62f, .49f, .55f);
        _mesh.Ball(White, new(1.76f, 3.06f, 0), .53f, .53f, .53f);

        for (int i = 0; i < 20; i++)
        {
            float a = i * MathF.Tau / 20;
            _mesh.Ball(White, brim + new Vector3(1.31f * MathF.Cos(a), 0, 1.46f * MathF.Sin(a)), .42f, .47f, .42f, 8);
        }
    }

    /// <summary>
    /// Two curled moustache halves over tapering locks.
    /// </summary>
    void MakeBeard()
    {
        for (int i = -3; i <= 3; i++)
        {
            float s = Math.Abs(i) / 3f;
            _mesh.Ball(White, new(i * .36f, -.8f + s, 1.48f - .7f * s), .49f, 1.65f - .83f * s, .56f);
        }

        for (int sign = -1; sign <= 1; sign += 2)
            _mesh.Ball(White, new(sign * .46f, .39f, 1.75f), .6f, .28f, .33f);
    }

    /// <summary>
    /// Padded coat and buckled belt on the rider's spine.
    /// </summary>
    void MakeBelly()
    {
        _mesh.Ball(Red, new(0, 1.5f, .35f), 2.95f, 4.65f, 2.85f);
        _mesh.Ring(Red, new(0, 1, .35f), new(0, 4.6f, .35f), new(2.85f, 2.15f), 1, .95f);
        _mesh.Ball(White, new(0, 4.7f, .35f), 2.7f, .65f, 2.1f);
        _mesh.Ball(White, new(0, -1.65f, .35f), 2.6f, .52f, 2.48f);
        _mesh.Ball(Gold, new(0, 1.4f, 3.17f), .22f, .22f, .22f);
        _mesh.Ball(Gold, new(0, 2.6f, 3.08f), .22f, .22f, .22f);
        _mesh.Ring(Black, new(0, -.75f, .6f), new(0, .1f, .6f), new(2.94f, 2.88f), 1, 1);
        _mesh.Box(Gold, new(0, -.31f, 3.5f), new(1.3f, 1.1f, .15f));
        _mesh.Box(Black, new(0, -.31f, 3.6f), new(.8f, .6f, .15f));
    }

    /// <summary>
    /// Ribbon crosses both lid and sides.
    /// </summary>
    void Gift(Vector3 at, int wrap)
    {
        _mesh.Box(wrap, at + new Vector3(0, 1.4f, 0), new(3.2f, 2.8f, 3.2f));
        _mesh.Box(wrap, at + new Vector3(0, 2.55f, 0), new(3.36f, .55f, 3.36f));
        _mesh.Box(Gold, at + new Vector3(0, 1.43f, 0), new(.52f, 2.87f, 3.41f));
        _mesh.Box(Gold, at + new Vector3(0, 1.43f, 0), new(3.41f, 2.87f, .52f));
        for (int sign = -1; sign <= 1; sign += 2)
            _mesh.Box(Gold, at + new Vector3(sign * .48f, 3.1f, 0), new(1.1f, .38f, .55f), sign * .45f);
    }

    /// <summary>
    /// Red lacquer tub with a high back and a pair of curved runners.
    /// </summary>
    void MakeSleigh()
    {
        _mesh.Box(Wine, new(0, 2, -2), new(12, 1, 23));
        _mesh.Box(Red, new(0, 5.3f, -13), new(12, 7, 1), pitch: -.24f);
        _mesh.Box(Gold, new(0, 8.8f, -13.9f), new(13, .8f, 1.4f));
        _mesh.Box(Red, new(0, 4, 9), new(12, 4, 1));
        _mesh.Box(Gold, new(0, 6, 9), new(13, .7f, 1.3f));

        for (int sign = -1; sign <= 1; sign += 2)
        {
            float x = sign * 5.8f;
            _mesh.Box(Red, new(x, 3.7f, -2), new(.8f, 4, 23));
            _mesh.Box(Gold, new(x, 5.7f, -2), new(1, .5f, 23));
            _mesh.Box(Red, new(x, 6, -10), new(.8f, 3, 7), pitch: .44f);
            _mesh.Box(Gold, new(x, 7.3f, -10), new(1, .52f, 8), pitch: .44f);
            _mesh.Box(Gold, new(x, .55f, -1), new(.8f, .8f, 26));
            for (int z = -10; z <= 8; z += 6)
            {
                _mesh.Box(Black, new(x, 1.3f, z), new(.65f, 1.7f, 1));
                _mesh.Ball(Gold, new(x, 3.8f, z), .65f, .55f, .55f);
            }

            for (int i = 0; i <= 20; i++)
            {
                float a = i * .2f;
                _mesh.Ball(Gold, new(x, 3 - 2.45f * MathF.Cos(a), 12 + 2.45f * MathF.Sin(a)), .5f, .54f, .54f, 8);
            }

            Gift(new(sign * 2.3f, 2.5f, -8), sign > 0 ? 0x008d67 : 0x2466cc);
        }

        Gift(new(0, 5.4f, -9), Red);
    }

    /// <summary>
    /// Layered pine with a spiral of ornaments and a brass star.
    /// </summary>
    void MakeTree()
    {
        _mesh.Box(0x653a2b, new(0, 5, 0), new(4, 10, 4));
        for (int i = 0; i < 5; i++)
        {
            float y = 6 + 8 * i;
            float radius = 19 - i * 2.9f;
            int green = i % 2 == 0 ? 0x187551 : 0x10573e;
            _mesh.Ring(green, new(0, y - 2, 0), new(0, y, 0), new(radius), 0, 1);
            _mesh.Ring(green, new(0, y, 0), new(0, y + 18, 0), new(radius), 1, 0);
            for (int j = 0; j < 24; j++)
            {
                float a = j * MathF.Tau / 24 + i;
                float h = 2.2f + MathF.Sin(a * 4);
                float r = radius * (1 - h / 18);
                _mesh.Ball(Bulbs[(i + j) % Bulbs.Length], new(r * MathF.Cos(a), y + h, r * MathF.Sin(a)), .95f, .95f, .95f, 8);
            }
        }

        for (int i = 0; i < 5; i++)
        {
            float a = i * MathF.Tau / 5;
            _mesh.Box(Gold, new(-2 * MathF.Sin(a), 56 + 2 * MathF.Cos(a), 0), new(2.4f, 5, 1.8f), a);
        }

        for (int i = -2; i <= 2; i++) Gift(new(i * 4, 0, 10 - Math.Abs(i)), i % 2 == 0 ? Red : 0x2466cc);
    }

    /// <summary>
    /// Stacked snowballs, carrot, coal, scarf and jointed metal arms with claw fingers.
    /// </summary>
    void MakeSnowman()
    {
        _mesh.Ball(White, new(0, 3, 0), 4, 4, 4);
        _mesh.Ball(White, new(0, 8, 0), 3.2f, 3.2f, 3.2f);
        _mesh.Ball(White, new(0, 12.5f, 0), 2.7f, 2.7f, 2.7f);
        _mesh.Ball(Red, new(0, 10.4f, 0), 3, .72f, 3);
        _mesh.Box(Red, new(1, 9, 3), new(1.25f, 4, .45f), .2f);
        _mesh.Ball(0xff7822, new(0, 12.5f, 3), .4f, .4f, 1.45f);
        _mesh.Box(Black, new(0, 14.8f, 0), new(6, .5f, 6));
        _mesh.Box(Black, new(0, 16, 0), new(4, 3, 4));
        for (int i = -2; i <= 2; i++) _mesh.Ball(Black, new(i * .48f, 11.4f + .1f * i * i, 2.45f), .18f, .18f, .18f);

        for (int s = -1; s <= 1; s += 2)
        {
            _mesh.Ball(Black, new(s, 13.35f, 2.38f), .3f, .3f, .3f);
            _mesh.Box(Steel, new(4 * s, 8, 0), new(4, .84f, .84f), -.3f * s);
            _mesh.Ball(Black, new(6 * s, 7.4f, 0), .89f, .89f, .89f);
            _mesh.Box(Steel, new(7 * s, 9, 0), new(1, 4, 1), -.55f * s);
            _mesh.Ball(Black, new(8 * s, 10.7f, 0), .75f, .75f, .75f);
            for (int i = -1; i <= 1; i++) _mesh.Box(Steel, new(8 * s + i * .65f, 11.6f, 0), new(.34f, 1.9f, .34f), -.48f * i);
        }
    }

    /// <summary>
    /// One ten-bulb scallop, centred on the local X axis.
    /// </summary>
    void MakeGarland()
    {
        for (int i = 0; i < 10; i++)
        {
            float x = i * 4 - 18;
            float y = .009f * x * x - 3.6f;
            _mesh.Box(Black, new(x, y, 0), new(4.4f, .2f, .2f), .018f * x);
            _mesh.Ball(Bulbs[i % Bulbs.Length], new(x, y - .78f, 0), .74f, 1, .74f, 8);
        }
    }
}
