using System;
using System.Collections.Generic;
using UnityEngine;

namespace RobotVacuum.Level
{
    /// <summary>Starter floor plans, shared by the in-app level editor and the Unity asset factory.</summary>
    public static class SampleLevels
    {
        /// <summary>A single 4 × 3 m room with the vacuum in the middle.</summary>
        public static void PopulateBlank(LevelData level)
        {
            level.Rooms.Clear();
            level.Doorways.Clear();
            level.WallStrokes.Clear();

            level.Rooms.Add(new Room
            {
                name = "Room 1",
                outline = LevelData.RectangleOutline(Vector2.zero, new Vector2(4f, 3f)),
                floorIndex = 0,
            });

            level.RobotSpawn = Vector2.zero;
        }

        /// <summary>
        /// Four rooms, two of them deliberately off-axis, wired together with doorways.
        /// The bedroom shares an exact edge with the hall so its doorway cuts both walls.
        /// </summary>
        public static void PopulateApartment(LevelData level)
        {
            level.Rooms.Clear();
            level.Doorways.Clear();
            level.WallStrokes.Clear();

            level.Rooms.Add(new Room
            {
                name = "Living Room",
                floorIndex = 0,
                outline = new List<Vector2>
                {
                    new Vector2(-2.4f, -1.8f), new Vector2(1.6f, -1.8f),
                    new Vector2(1.6f, 1.4f), new Vector2(-2.4f, 1.4f),
                },
            });

            level.Rooms.Add(new Room
            {
                name = "Kitchen",
                floorIndex = 1,
                outline = new List<Vector2>
                {
                    new Vector2(1.6f, -1.8f), new Vector2(4.6f, -1.2f),
                    new Vector2(4.6f, 1.0f), new Vector2(1.6f, 1.4f),
                },
            });

            level.Rooms.Add(new Room
            {
                name = "Hall",
                floorIndex = 2,
                outline = new List<Vector2>
                {
                    new Vector2(-2.4f, -1.8f), new Vector2(1.6f, -1.8f),
                    new Vector2(1.2f, -3.2f), new Vector2(-2.0f, -3.4f),
                },
            });

            level.Rooms.Add(new Room
            {
                name = "Bedroom",
                floorIndex = 4,
                outline = new List<Vector2>
                {
                    new Vector2(-2.0f, -3.4f), new Vector2(-2.4f, -1.8f),
                    new Vector2(-4.923f, -2.431f), new Vector2(-4.523f, -4.031f),
                },
            });

            level.Doorways.Add(new Doorway { roomA = 0, roomB = 1, center = new Vector2(1.6f, 0.2f), width = 1.0f });
            level.Doorways.Add(new Doorway { roomA = 0, roomB = 2, center = new Vector2(-0.4f, -1.8f), width = 1.1f });
            level.Doorways.Add(new Doorway { roomA = 2, roomB = 3, center = new Vector2(-2.2f, -2.6f), width = 0.9f });

            level.RobotSpawn = new Vector2(-0.4f, -0.2f);
        }

        /// <summary>A starter house plan that people can add to their library from Import.</summary>
        public readonly struct HousePlan
        {
            public readonly string Name;
            public readonly string Description;
            public readonly Action<LevelData> Populate;

            public HousePlan(string name, string description, Action<LevelData> populate)
            {
                Name = name;
                Description = description;
                Populate = populate;
            }
        }

        /// <summary>
        /// Furnished plans shaped like common North American homes. They are not put in the library on
        /// first launch; Import offers them so a fresh install starts empty.
        /// </summary>
        public static readonly IReadOnlyList<HousePlan> HousePlans = new[]
        {
            new HousePlan("Ranch house", "One level, 3 bedrooms, 2 bathrooms, 13 × 8 m", PopulateRanch),
            new HousePlan("Craftsman bungalow", "2 bedrooms, 1 bathroom, 10 × 8.4 m", PopulateBungalow),
            new HousePlan("Modern farmhouse", "Open great room and kitchen, primary suite, 13 × 9 m", PopulateFarmhouse),
            new HousePlan("Colonial main floor", "Center hall with stairs, formal rooms, 10 × 8 m", PopulateColonial),
        };

        const int Hardwood = 0, Tile = 1, LowCarpet = 2, HighCarpet = 3, AreaRug = 4;

        /// <summary>
        /// Lays out a plan in metres from its south-west corner and centres it on the origin.
        /// Rooms are axis-aligned rectangles; a doorway cuts the wall the two rooms share.
        /// </summary>
        sealed class PlanBuilder
        {
            readonly LevelData level;
            readonly Vector2 offset;

            public PlanBuilder(LevelData level, float width, float depth)
            {
                this.level = level;
                offset = new Vector2(-width * 0.5f, -depth * 0.5f);
                level.Rooms.Clear();
                level.Doorways.Clear();
                level.WallStrokes.Clear();
                level.Obstacles.Clear();
            }

            Vector2 At(float x, float y) => new Vector2(x, y) + offset;

            public int Room(string name, int floor, float x0, float y0, float x1, float y1)
            {
                level.Rooms.Add(new Room
                {
                    name = name,
                    floorIndex = floor,
                    outline = LevelData.RectangleOutline(At((x0 + x1) * 0.5f, (y0 + y1) * 0.5f), new Vector2(x1 - x0, y1 - y0)),
                });
                return level.Rooms.Count - 1;
            }

            public void Door(int roomA, int roomB, float x, float y, float width) =>
                level.Doorways.Add(new Doorway { roomA = roomA, roomB = roomB, center = At(x, y), width = width });

            public void Furniture(ObstacleKind kind, string name, float x, float y, float width, float depth, float rotation = 0f) =>
                level.Obstacles.Add(new Obstacle
                {
                    kind = kind,
                    name = name,
                    center = At(x, y),
                    size = new Vector2(width, depth),
                    rotation = rotation,
                    blocksVacuum = Obstacle.DefaultBlocks(kind),
                });

            public void Spawn(float x, float y) => level.RobotSpawn = At(x, y);
        }

        /// <summary>A single-storey ranch: living, kitchen and primary bedroom along the back, a long hall, three small rooms in front.</summary>
        public static void PopulateRanch(LevelData level)
        {
            var b = new PlanBuilder(level, 13f, 8f);
            int living = b.Room("Living Room", Hardwood, 0f, 4.2f, 5.5f, 8f);
            int kitchen = b.Room("Kitchen", Tile, 5.5f, 4.2f, 9f, 8f);
            int primary = b.Room("Primary Bedroom", LowCarpet, 9f, 4.2f, 13f, 8f);
            int hall = b.Room("Hall", Hardwood, 0f, 3f, 13f, 4.2f);
            int bed2 = b.Room("Bedroom 2", LowCarpet, 0f, 0f, 3.5f, 3f);
            int bath = b.Room("Bathroom", Tile, 3.5f, 0f, 5.5f, 3f);
            int bed3 = b.Room("Bedroom 3", LowCarpet, 5.5f, 0f, 9f, 3f);
            int bath2 = b.Room("Primary Bath", Tile, 9f, 0f, 11f, 3f);
            int laundry = b.Room("Laundry", Tile, 11f, 0f, 13f, 3f);

            b.Door(living, hall, 2.75f, 4.2f, 2.0f);
            b.Door(kitchen, living, 5.5f, 6.1f, 2.5f);
            b.Door(kitchen, hall, 7.25f, 4.2f, 0.9f);
            b.Door(primary, hall, 10f, 4.2f, 0.9f);
            b.Door(bed2, hall, 2.5f, 3f, 0.85f);
            b.Door(bath, hall, 4.5f, 3f, 0.8f);
            b.Door(bed3, hall, 7.25f, 3f, 0.85f);
            b.Door(bath2, hall, 10f, 3f, 0.8f);
            b.Door(laundry, hall, 12f, 3f, 0.8f);

            b.Furniture(ObstacleKind.Sofa, "Sofa", 2.75f, 7.45f, 2.2f, 0.9f);
            b.Furniture(ObstacleKind.Table, "Coffee table", 2.75f, 6.4f, 1.2f, 0.6f);
            b.Furniture(ObstacleKind.Cabinet, "TV stand", 0.33f, 6.1f, 1.6f, 0.45f, 90f);
            b.Furniture(ObstacleKind.Counter, "Counter", 7.25f, 7.6f, 3.0f, 0.6f);
            b.Furniture(ObstacleKind.Counter, "Counter", 8.6f, 5.9f, 2.0f, 0.6f, 90f);
            b.Furniture(ObstacleKind.Counter, "Island", 6.9f, 5.8f, 1.6f, 0.9f);
            b.Furniture(ObstacleKind.Bed, "Queen bed", 11f, 6.85f, 1.6f, 2.1f);
            b.Furniture(ObstacleKind.Cabinet, "Nightstand", 9.75f, 7.65f, 0.5f, 0.45f);
            b.Furniture(ObstacleKind.Cabinet, "Nightstand", 12.25f, 7.65f, 0.5f, 0.45f);
            b.Furniture(ObstacleKind.Cabinet, "Dresser", 12.65f, 5.2f, 1.4f, 0.5f, 90f);
            b.Furniture(ObstacleKind.Bed, "Full bed", 1.1f, 0.85f, 1.4f, 1.95f, 90f);
            b.Furniture(ObstacleKind.Cabinet, "Dresser", 3.2f, 1.0f, 1.0f, 0.45f, 90f);
            b.Furniture(ObstacleKind.Cabinet, "Vanity", 4.5f, 0.35f, 1.2f, 0.5f);
            b.Furniture(ObstacleKind.Box, "Bathtub", 5.0f, 1.55f, 0.75f, 1.5f);
            b.Furniture(ObstacleKind.Box, "Toilet", 3.875f, 1.6f, 0.45f, 0.7f);
            b.Furniture(ObstacleKind.Bed, "Full bed", 7.925f, 1.0f, 1.4f, 1.95f, 90f);
            b.Furniture(ObstacleKind.Cabinet, "Dresser", 6.2f, 0.33f, 1.0f, 0.45f);
            b.Furniture(ObstacleKind.Cabinet, "Vanity", 10f, 0.35f, 1.2f, 0.5f);
            b.Furniture(ObstacleKind.Box, "Shower", 10.45f, 1.6f, 0.9f, 0.9f);
            b.Furniture(ObstacleKind.Box, "Toilet", 9.375f, 1.6f, 0.45f, 0.7f);
            b.Furniture(ObstacleKind.Box, "Washer", 11.5f, 0.45f, 0.7f, 0.7f);
            b.Furniture(ObstacleKind.Box, "Dryer", 12.3f, 0.45f, 0.7f, 0.7f);

            b.Spawn(1.5f, 5.2f);
        }

        /// <summary>A craftsman bungalow: living and dining across the front, a short hall to two bedrooms, the bath and a galley kitchen.</summary>
        public static void PopulateBungalow(LevelData level)
        {
            var b = new PlanBuilder(level, 10f, 8.4f);
            int living = b.Room("Living Room", AreaRug, 0f, 4.6f, 5.2f, 8.4f);
            int dining = b.Room("Dining Room", Hardwood, 5.2f, 4.6f, 10f, 8.4f);
            int hall = b.Room("Hall", Hardwood, 3.6f, 2.2f, 5.2f, 4.6f);
            int bath = b.Room("Bathroom", Tile, 3.6f, 0f, 5.2f, 2.2f);
            int bed1 = b.Room("Bedroom 1", LowCarpet, 0f, 0f, 3.6f, 4.6f);
            int bed2 = b.Room("Bedroom 2", LowCarpet, 5.2f, 0f, 8f, 4.6f);
            int kitchen = b.Room("Kitchen", Tile, 8f, 0f, 10f, 4.6f);

            b.Door(living, hall, 4.4f, 4.6f, 1.0f);
            b.Door(hall, bath, 4.4f, 2.2f, 0.8f);
            b.Door(hall, bed1, 3.6f, 3.4f, 0.85f);
            b.Door(hall, bed2, 5.2f, 3.4f, 0.85f);
            b.Door(dining, kitchen, 9f, 4.6f, 1.2f);
            b.Door(living, dining, 5.2f, 6.5f, 2.4f);

            b.Furniture(ObstacleKind.Sofa, "Sofa", 2.3f, 7.85f, 2.2f, 0.9f);
            b.Furniture(ObstacleKind.Table, "Coffee table", 2.3f, 6.6f, 1.1f, 0.6f);
            b.Furniture(ObstacleKind.Cabinet, "TV stand", 0.33f, 6.5f, 1.5f, 0.45f, 90f);
            b.Furniture(ObstacleKind.Chair, "Armchair", 4.2f, 7.6f, 0.8f, 0.8f);
            b.Furniture(ObstacleKind.Table, "Dining table", 7.6f, 6.5f, 1.8f, 1.0f);
            b.Furniture(ObstacleKind.Chair, "Chair", 7.0f, 5.7f, 0.45f, 0.45f);
            b.Furniture(ObstacleKind.Chair, "Chair", 8.2f, 5.7f, 0.45f, 0.45f);
            b.Furniture(ObstacleKind.Chair, "Chair", 7.0f, 7.3f, 0.45f, 0.45f);
            b.Furniture(ObstacleKind.Chair, "Chair", 8.2f, 7.3f, 0.45f, 0.45f);
            b.Furniture(ObstacleKind.Cabinet, "Sideboard", 7.6f, 8.075f, 1.6f, 0.45f);
            b.Furniture(ObstacleKind.Box, "Bathtub", 4.4f, 0.45f, 1.4f, 0.7f);
            b.Furniture(ObstacleKind.Box, "Toilet", 3.925f, 1.3f, 0.45f, 0.7f);
            b.Furniture(ObstacleKind.Cabinet, "Vanity", 4.85f, 1.4f, 0.8f, 0.5f, 90f);
            b.Furniture(ObstacleKind.Bed, "Queen bed", 1.1f, 2.3f, 1.6f, 2.0f, 90f);
            b.Furniture(ObstacleKind.Cabinet, "Dresser", 1.8f, 0.35f, 1.2f, 0.5f);
            b.Furniture(ObstacleKind.Bed, "Full bed", 6.95f, 1.6f, 1.4f, 1.9f, 90f);
            b.Furniture(ObstacleKind.Cabinet, "Dresser", 6.9f, 4.275f, 1.0f, 0.45f);
            b.Furniture(ObstacleKind.Counter, "Counter", 9.6f, 2.0f, 3.0f, 0.6f, 90f);
            b.Furniture(ObstacleKind.Counter, "Counter", 8.65f, 0.4f, 1.1f, 0.6f);

            b.Spawn(2.0f, 5.3f);
        }

        /// <summary>A modern farmhouse: one big great room and kitchen, mudroom and pantry off the kitchen, foyer, office and primary suite in front.</summary>
        public static void PopulateFarmhouse(LevelData level)
        {
            var b = new PlanBuilder(level, 13f, 9f);
            int great = b.Room("Great Room", Hardwood, 0f, 3.5f, 6.5f, 9f);
            int kitchen = b.Room("Kitchen", Tile, 6.5f, 3.5f, 11f, 9f);
            int mudroom = b.Room("Mudroom", Tile, 11f, 5f, 13f, 9f);
            int pantry = b.Room("Pantry", Tile, 11f, 3.5f, 13f, 5f);
            int foyer = b.Room("Foyer", Tile, 0f, 0f, 2.5f, 3.5f);
            int office = b.Room("Office", Hardwood, 2.5f, 0f, 6f, 3.5f);
            int powder = b.Room("Powder Room", Tile, 6f, 0f, 7.6f, 3.5f);
            int primary = b.Room("Primary Suite", HighCarpet, 7.6f, 0f, 13f, 3.5f);

            b.Door(great, kitchen, 6.5f, 6.25f, 4.0f);
            b.Door(kitchen, mudroom, 11f, 7f, 0.9f);
            b.Door(kitchen, pantry, 11f, 4.25f, 0.7f);
            b.Door(great, foyer, 1.25f, 3.5f, 1.5f);
            b.Door(office, foyer, 2.5f, 1.75f, 0.9f);
            b.Door(powder, kitchen, 7.05f, 3.5f, 0.75f);
            b.Door(primary, kitchen, 8.2f, 3.5f, 0.9f);

            b.Furniture(ObstacleKind.Sofa, "Sectional", 3.25f, 6.0f, 2.6f, 0.95f);
            b.Furniture(ObstacleKind.Table, "Coffee table", 3.25f, 7.1f, 1.2f, 0.7f);
            b.Furniture(ObstacleKind.Cabinet, "Media console", 3.25f, 8.675f, 1.8f, 0.45f);
            b.Furniture(ObstacleKind.Chair, "Armchair", 1.3f, 7.3f, 0.8f, 0.8f);
            b.Furniture(ObstacleKind.Chair, "Armchair", 5.2f, 7.3f, 0.8f, 0.8f);
            b.Furniture(ObstacleKind.Counter, "Counter", 8.75f, 8.575f, 3.6f, 0.65f);
            b.Furniture(ObstacleKind.Counter, "Island", 8.75f, 6.6f, 2.4f, 1.0f);
            b.Furniture(ObstacleKind.Table, "Dining table", 8.75f, 4.7f, 1.8f, 0.9f);
            b.Furniture(ObstacleKind.Cabinet, "Bench", 12.675f, 7.5f, 1.4f, 0.45f, 90f);
            b.Furniture(ObstacleKind.Cabinet, "Cubbies", 11.8f, 8.675f, 1.0f, 0.45f);
            b.Furniture(ObstacleKind.Cabinet, "Shelves", 12.7f, 4.25f, 1.1f, 0.4f, 90f);
            b.Furniture(ObstacleKind.Cabinet, "Console", 0.3f, 1.75f, 1.0f, 0.4f, 90f);
            b.Furniture(ObstacleKind.Table, "Desk", 4.25f, 0.5f, 1.5f, 0.7f);
            b.Furniture(ObstacleKind.Chair, "Desk chair", 4.25f, 1.2f, 0.55f, 0.55f);
            b.Furniture(ObstacleKind.Cabinet, "Bookshelf", 5.7f, 2.2f, 1.2f, 0.4f, 90f);
            b.Furniture(ObstacleKind.Cabinet, "Vanity", 6.35f, 1.5f, 0.8f, 0.5f, 90f);
            b.Furniture(ObstacleKind.Box, "Toilet", 6.8f, 0.45f, 0.45f, 0.7f);
            b.Furniture(ObstacleKind.Bed, "King bed", 11.85f, 1.75f, 1.95f, 2.1f, 90f);
            b.Furniture(ObstacleKind.Cabinet, "Nightstand", 12.675f, 0.4f, 0.5f, 0.45f, 90f);
            b.Furniture(ObstacleKind.Cabinet, "Nightstand", 12.675f, 3.1f, 0.5f, 0.45f, 90f);
            b.Furniture(ObstacleKind.Cabinet, "Dresser", 9.0f, 0.35f, 1.6f, 0.5f);

            b.Spawn(1.0f, 4.3f);
        }

        /// <summary>The main floor of a two-storey colonial: a centre hall with the stairs, living and den on one side, dining and kitchen on the other.</summary>
        public static void PopulateColonial(LevelData level)
        {
            var b = new PlanBuilder(level, 10f, 8f);
            int hall = b.Room("Center Hall", Hardwood, 4f, 1.6f, 6f, 8f);
            int powder = b.Room("Powder Room", Tile, 4f, 0f, 6f, 1.6f);
            int living = b.Room("Living Room", AreaRug, 0f, 3.6f, 4f, 8f);
            int den = b.Room("Den", HighCarpet, 0f, 0f, 4f, 3.6f);
            int dining = b.Room("Dining Room", Hardwood, 6f, 4.4f, 10f, 8f);
            int kitchen = b.Room("Kitchen", Tile, 6f, 0f, 10f, 4.4f);

            b.Door(hall, powder, 5f, 1.6f, 0.7f);
            b.Door(hall, living, 4f, 5.8f, 1.4f);
            b.Door(den, hall, 4f, 2.6f, 0.85f);
            b.Door(dining, hall, 6f, 6.2f, 1.4f);
            b.Door(dining, kitchen, 8f, 4.4f, 1.2f);
            b.Door(kitchen, hall, 6f, 3.0f, 0.9f);

            b.Furniture(ObstacleKind.Stairs, "Stairs", 5.45f, 4.5f, 0.9f, 1.6f);
            b.Furniture(ObstacleKind.Sofa, "Sofa", 0.55f, 5.8f, 2.2f, 0.9f, 90f);
            b.Furniture(ObstacleKind.Table, "Coffee table", 1.7f, 5.8f, 0.6f, 1.1f);
            b.Furniture(ObstacleKind.Cabinet, "Bookcase", 2.4f, 7.675f, 1.2f, 0.45f);
            b.Furniture(ObstacleKind.Chair, "Armchair", 3.0f, 4.4f, 0.8f, 0.8f);
            b.Furniture(ObstacleKind.Sofa, "Sofa", 1.8f, 0.55f, 2.0f, 0.9f);
            b.Furniture(ObstacleKind.Cabinet, "TV stand", 1.8f, 3.275f, 1.4f, 0.45f);
            b.Furniture(ObstacleKind.Table, "Dining table", 8f, 6.2f, 2.0f, 1.0f);
            b.Furniture(ObstacleKind.Chair, "Chair", 7.4f, 5.4f, 0.45f, 0.45f);
            b.Furniture(ObstacleKind.Chair, "Chair", 8.6f, 5.4f, 0.45f, 0.45f);
            b.Furniture(ObstacleKind.Chair, "Chair", 7.4f, 7.0f, 0.45f, 0.45f);
            b.Furniture(ObstacleKind.Chair, "Chair", 8.6f, 7.0f, 0.45f, 0.45f);
            b.Furniture(ObstacleKind.Cabinet, "Hutch", 9.65f, 6.2f, 1.6f, 0.5f, 90f);
            b.Furniture(ObstacleKind.Counter, "Counter", 9.575f, 2.0f, 3.0f, 0.65f, 90f);
            b.Furniture(ObstacleKind.Counter, "Counter", 7.6f, 0.425f, 2.4f, 0.65f);
            b.Furniture(ObstacleKind.Counter, "Island", 7.8f, 2.4f, 1.6f, 0.9f);
            b.Furniture(ObstacleKind.Cabinet, "Vanity", 4.55f, 0.325f, 0.8f, 0.45f);
            b.Furniture(ObstacleKind.Box, "Toilet", 5.6f, 0.45f, 0.45f, 0.7f);

            b.Spawn(4.8f, 7.4f);
        }
    }
}
