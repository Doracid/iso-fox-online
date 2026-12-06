using System.Collections.Generic;
using UnityEngine;

internal static class CapitalLayout
{
    internal enum Activity { None, Trial, Arena, BossRaid, Challenge, TowerDefense }

    internal const float PlazaRadius = 12f;
    internal const float WellRadius = 2.05f;
    internal const int DistrictsPerAxis = 6;
    internal const int PlotsPerAxis = 3;
    internal const float CivicHalfWidth = 19.5f;
    internal const float DistrictSize = 16f;
    internal const float HouseSpacing = 4.72f;
    internal const float AlleyWidth = 1.38f;
    internal const float CityHalfWidth = CivicHalfWidth + DistrictsPerAxis * DistrictSize * .5f;
    internal const float CityRoadEnd = CityHalfWidth + 8f;
    internal const float BoundaryDistance = CityRoadEnd * 3f;
    internal static readonly Rect Field = Centered(Vector2.zero, 2f * BoundaryDistance, 2f * BoundaryDistance);
    internal static readonly Vector2 Spawn = new(0f, -18.5f);
    internal static readonly Rect Practice = Centered(new(-15f, 14f), 20f, 12f);
    internal static readonly Rect SurvivalTrial = Centered(new(-256f, 72f), 20f, 20f);
    internal static readonly Rect Library = Centered(Practice.center + new Vector2(-3.55f, 1.15f), 11.7f, 7.45f);
    internal static readonly Rect LibrarySteps = Rect.MinMaxRect(Library.center.x - 4.8f, Library.yMin - 1.22f,
        Library.center.x + 4.8f, Library.yMin + .04f);
    internal static readonly Vector2 Cottage = new(14.35f, 6.55f);
    internal static readonly Rect CottageFootprint = Centered(Cottage, 3.5f, 3.1f);
    internal static readonly Vector2 CottageDoor = new(CottageFootprint.xMin - .64f, Cottage.y - .28f);
    internal static readonly Vector2 Witch = Cottage + new Vector2(1.2f, -2.25f);
    internal static readonly Rect Temple = Centered(new(0f, 19.2f), 8.5f, 8.8f);
    internal static readonly Rect TempleSteps = Rect.MinMaxRect(Temple.center.x - 3.8f, Temple.yMin - 2f,
        Temple.center.x + 3.8f, Temple.yMin + .1f);
    internal static readonly Vector2[] GateDirections = { Vector2.down, Vector2.right, Vector2.up, Vector2.left };

    internal static Vector2 GateCenter(Vector2 outward) => outward * (CityHalfWidth + 1.8f);

    internal static Vector2 Across(Vector2 outward) => new(-outward.y, outward.x);

    internal static Rect GatePier(Vector2 outward, int side)
    {
        Vector2 center = GateCenter(outward) + Across(outward) * (3.48f * side);
        return outward.x == 0f ? Centered(center, 1.26f, 1.5f) : Centered(center, 1.5f, 1.26f);
    }

    internal static readonly Vector2[] Statues =
    {
        new(-3.65f, 3.65f), new(3.65f, 3.65f), new(3.65f, -3.65f), new(-3.65f, -3.65f)
    };

    internal static readonly Rect[] Avenues = BuildAvenues();
    internal static readonly Rect[] Boulevards =
    {
        Rect.MinMaxRect(-CityRoadEnd - 3f, -3.3f, -8.6f, 3.3f),
        Rect.MinMaxRect(8.6f, -3.3f, CityRoadEnd + 3f, 3.3f),
        Rect.MinMaxRect(-3.3f, -CityRoadEnd - 3f, 3.3f, -8.6f),
        Rect.MinMaxRect(-3.3f, Temple.yMax + 1.1f, 3.3f, CityRoadEnd + 3f),
        Rect.MinMaxRect(-3.3f, Temple.yMax + 1.1f, 8f, Temple.yMax + 4.6f),
        Rect.MinMaxRect(4.63f, 8.6f, 8f, Temple.yMax + 4.6f)
    };

    internal static readonly Rect[] CountryRoads = BuildCountryRoads();
    private static Rect[] BuildCountryRoads()
    {
        var roads = new List<Rect>();
        foreach (Vector2 outward in GateDirections)
        {
            float length = BoundaryDistance - CityRoadEnd;
            Vector2 center = outward * (CityRoadEnd + length * .5f);
            roads.Add(outward.x == 0 ? Centered(center, 6f, length) : Centered(center, length, 6f));
        }
        foreach (var site in ValleyMarket.Worksites)
            roads.Add(Centered(new Vector2(site.Position.x, site.Position.y * .5f), 3.6f, Mathf.Abs(site.Position.y)));
        return roads.ToArray();
    }

    internal static readonly Rect[] Parks =
    {
        Centered(new(-31f, -15.75f), 9.4f, 4.8f), Centered(new(-15.45f, -13.6f), 5.1f, 5.8f),
        Centered(new(15.65f, -14f), 5f, 7.8f), Centered(new(15.5f, 14.4f), 5.3f, 6.6f),
        Centered(new(30f, 15.8f), 10.3f, 4.7f), Centered(new(-56.8f, 14.9f), 10.8f, 6.6f),
        Centered(new(46f, -15.4f), 10.6f, 5.6f), Centered(new(-15.5f, 44f), 5.2f, 10.4f),
        Centered(new(15.4f, -44f), 5.4f, 10.4f), Centered(new(12.4f, 62.3f), 11.2f, 7.2f),
        Centered(new(-12f, -62.3f), 12f, 7.2f)
    };

    internal static readonly Rect[] Shops =
    {
        Centered(new(-20.2f, -8.05f), 3.6f, 3.4f), Centered(new(16.2f, -5.35f), 3.8f, 3.6f),
        Centered(new(10.8f, 14.4f), 3.4f, 3.5f)
    };

    // Stable entrance slots; append new ones rather than renumbering return links.
    internal const int TrialEntrance = 0, ArenaEntrance = 1, RaidEntrance = 2, ChallengeEntrance = 3, TdEntrance = 4;
    internal const float EntranceRadius = 3.15f, EntranceSeconds = 3f;
    internal static readonly (Vector2 Center, Activity Mode)[] Entrances =
    {
        (new(-6.55f, -26f), Activity.Trial), (new(28f, 6.55f), Activity.Arena),
        (new(-29f, 6.55f), Activity.BossRaid), (new(6.55f, 42f), Activity.Challenge),
        (new(46f, -6.55f), Activity.TowerDefense)
    };

    internal static Vector2 TdPortal => Entrances[TdEntrance].Center;

    internal static Vector2 RaidReturn(int index)
    {
        Vector2 entrance = Entrances[RaidEntrance].Center;
        return new Vector2(entrance.x + (index % 4 - 1.5f) * .85f,
            entrance.y - EntranceRadius - .95f - index / 4 * .85f);
    }

    internal static bool InsideEntrance(int slot, Vector2 position)
        => (position - Entrances[slot].Center).sqrMagnitude <= EntranceRadius * EntranceRadius;

    internal static bool NeedsEntranceClearance(Rect bounds)
    {
        const float radius = EntranceRadius + 1f;
        foreach (var entrance in Entrances)
        {
            Vector2 c = entrance.Center;
            Vector2 nearest = new(Mathf.Clamp(c.x, bounds.xMin, bounds.xMax), Mathf.Clamp(c.y, bounds.yMin, bounds.yMax));
            if ((nearest - c).sqrMagnitude <= radius * radius) return true;
        }
        return false;
    }

    internal static readonly (Rect Area, Rect[] Homes, Rect Commons, bool Green)[] Districts = BuildDistricts();
    internal static readonly (Rect Footprint, Rect Walkway, Vector2 Front, bool OnBoulevard)[] RoadsideHomes = BuildRoadsideHomes();

    internal static Rect Centered(Vector2 center, float width, float height)
        => new(center - new Vector2(width, height) * .5f, new Vector2(width, height));

    internal static Vector2 SpawnSlot(int index)
    {
        return Spawn + new Vector2(Offset(index % 4) * 1.2f, Offset(index / 4) * .95f);

        static int Offset(int slot) => slot switch { 0 => -1, 1 => 1, 2 => -3, _ => 3 };
    }

    private static (Rect Area, Rect[] Homes, Rect Commons, bool Green)[] BuildDistricts()
    {
        const int last = DistrictsPerAxis - 1;
        const int lastPlot = PlotsPerAxis - 1;
        var districts = new (Rect Area, Rect[] Homes, Rect Commons, bool Green)[DistrictsPerAxis * DistrictsPerAxis];
        for (int row = 0; row < DistrictsPerAxis; row++)
        for (int column = 0; column < DistrictsPerAxis; column++)
        {
            int district = row * DistrictsPerAxis + column;
            Vector2 center = new(DistrictCenter(column), DistrictCenter(row));
            bool outer = row == 0 || row == last || column == 0 || column == last;
            bool commons = !outer || (row + column) % 3 == 1;
            var homes = new List<Rect>(PlotsPerAxis * PlotsPerAxis);
            for (int y = 0; y < PlotsPerAxis; y++)
            for (int x = 0; x < PlotsPerAxis; x++)
            {
                int plot = y * PlotsPerAxis + x;
                int motif = district * 31 + plot * 13;
                bool outsideRow = (y == 0 && row == 0) || (y == lastPlot && row == last);
                bool outsideColumn = (x == 0 && column == 0) || (x == lastPlot && column == last);
                if ((commons && plot == 4) || ((outsideRow || outsideColumn) && (district + plot) % 4 != 0)
                    || (outer && plot != 4 && (district + 3 * plot) % 9 == 2))
                    continue;

                Vector2 point = center + new Vector2((x - 1) * HouseSpacing + (motif % 3 - 1) * .07f,
                    (y - 1) * HouseSpacing + (motif % 5 - 2) * .035f);
                homes.Add(Centered(point, 2.5f + motif % 5 * .145f, 2.49f + motif % 7 * .096f));
            }

            districts[district] = (Centered(center, DistrictSize, DistrictSize), homes.ToArray(),
                commons ? Centered(center, 3.72f, 3.72f) : default, (row + column) % 2 == 0);
        }
        return districts;
    }

    private static (Rect Footprint, Rect Walkway, Vector2 Front, bool OnBoulevard)[] BuildRoadsideHomes()
    {
        const float plazaClearance = PlazaRadius + 1.2f;
        var homes = new List<(Rect Footprint, Rect Walkway, Vector2 Front, bool OnBoulevard)>();
        var occupied = new List<Rect>();
        for (int direction = 0; direction < GateDirections.Length; direction++)
        {
            Vector2 outward = GateDirections[direction];
            Vector2 across = Across(outward);
            for (int side = -1; side <= 1; side += 2)
            for (int row = 0; row < 2; row++)
            {
                bool frontRow = row == 0;
                // Leave space for the taller foreground roofs on the two boulevards closest to the camera.
                bool foreground = outward == Vector2.down || outward == Vector2.left;
                float start = outward == Vector2.up ? 29f : frontRow ? (foreground ? 20.5f : 16.7f) : 21.2f;
                float along = start + (side + 1) * .46f;
                float end = CityHalfWidth - (frontRow ? 10.5f : 20.8f);
                while (along < end)
                {
                    int variation = (homes.Count + direction * 7) % 4;
                    float width = 3.13f + variation * .115f;
                    float depth = 3.16f + (variation % 3) * .22f;
                    float lateral = frontRow ? 8.55f : 13.55f;
                    Vector2 center = outward * along + across * (side * lateral);
                    Rect footprint = StreetRect(center, width, depth);
                    Rect margin = StreetRect(center, width + .44f, depth + .44f);
                    Rect spacing = Centered(center, footprint.width + 1.90f, footprint.height + 1.90f);
                    Vector2 nearestPlazaPoint = new(Mathf.Clamp(0f, margin.xMin, margin.xMax), Mathf.Clamp(0f, margin.yMin, margin.yMax));
                    if (nearestPlazaPoint.sqrMagnitude < plazaClearance * plazaClearance
                        || Overlaps(margin, Parks) || Overlaps(margin, Avenues) || Overlaps(margin, Boulevards)
                        || NeedsEntranceClearance(spacing) || Overlaps(spacing, Shops) || margin.Overlaps(Practice) || margin.Overlaps(Temple) || margin.Overlaps(TempleSteps)
                        || spacing.Overlaps(CottageFootprint) || occupied.Exists(spacing.Overlaps))
                    {
                        along += .37f;
                        continue;
                    }

                    float sidewalk = frontRow ? 5.78f : 11.0f;
                    Vector2 path = center - across * (side * (lateral - sidewalk) * .5f);
                    Rect walkway = StreetRect(path, 1.28f, lateral - sidewalk + .7f);
                    homes.Add((footprint, walkway, -across * side, frontRow));
                    occupied.Add(footprint);
                    along += 4.73f;
                }

                Rect StreetRect(Vector2 center, float length, float depth)
                    => outward.x == 0f ? Centered(center, depth, length) : Centered(center, length, depth);
            }
        }
        return homes.ToArray();

        static bool Overlaps(Rect lot, Rect[] areas)
        {
            foreach (Rect area in areas)
                if (lot.Overlaps(area)) return true;
            return false;
        }
    }

    private static float DistrictCenter(int index)
    {
        float slot = index + .5f - DistrictsPerAxis * .5f;
        return Mathf.Sign(slot) * CivicHalfWidth + slot * DistrictSize;
    }

    private static Rect[] BuildAvenues()
    {
        int edgeCount = DistrictsPerAxis / 2 + 1;
        var roads = new Rect[edgeCount * 4 + 1];
        float span = CityHalfWidth * 2f + 2.9f;
        int road = 0;
        for (int i = 0; i < edgeCount; i++)
        {
            float edge = CivicHalfWidth + i * DistrictSize;
            roads[road++] = Centered(new(-edge, 0f), 2.9f, span);
            roads[road++] = Centered(new(edge, 0f), 2.9f, span);
            roads[road++] = Centered(new(0f, -edge), span, 2.9f);
            if (i != 0) roads[road++] = Centered(new(0f, edge), span, 2.9f);
        }
        roads[road++] = Rect.MinMaxRect(-span * .5f, CivicHalfWidth - 1.45f, Practice.xMin - .2f, CivicHalfWidth + 1.45f);
        roads[road] = Rect.MinMaxRect(7.9f, CivicHalfWidth - 1.45f, span * .5f, CivicHalfWidth + 1.45f);
        return roads;
    }
}
