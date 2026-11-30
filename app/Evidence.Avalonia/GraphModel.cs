using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Evidence;

internal sealed class GraphModel
{
    private string _cachedFingerprint = string.Empty;
    private IReadOnlyDictionary<string, Vector2> _cachedPositions =
        new Dictionary<string, Vector2>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, Vector2> GetLayout(IReadOnlyCollection<string> paths,
        IReadOnlyDictionary<string, List<string>> links, float width, float height)
    {
        var orderedPaths = paths.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        var edges = new HashSet<(int From, int To)>();
        var indexes = orderedPaths.Select((path, index) => (path, index))
            .ToDictionary(item => item.path, item => item.index, StringComparer.OrdinalIgnoreCase);
        foreach (var (source, targets) in links)
        {
            if (!indexes.TryGetValue(source, out var from))
                continue;
            foreach (var target in targets)
            {
                if (!indexes.TryGetValue(target, out var to) || from == to)
                    continue;
                edges.Add(from < to ? (from, to) : (to, from));
            }
        }

        var fingerprint = Fingerprint(orderedPaths, edges, width, height);
        if (fingerprint == _cachedFingerprint)
            return _cachedPositions;

        var positions = Layout(orderedPaths.Length, edges, width, height);
        var result = new Dictionary<string, Vector2>(orderedPaths.Length,
            StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < orderedPaths.Length; index++)
            result[orderedPaths[index]] = positions[index];

        _cachedFingerprint = fingerprint;
        _cachedPositions = result;
        return result;
    }

    private static Vector2[] Layout(int count, IReadOnlySet<(int From, int To)> edges,
        float width, float height)
    {
        if (count == 0)
            return [];

        var positions = Enumerable.Range(0, count).Select(index =>
        {
            var angle = 2 * Math.PI * index / count - Math.PI / 2;
            var radius = Math.Min(width, height) * 0.34;
            return new Vector2((float)(width / 2 + radius * Math.Cos(angle)),
                (float)(height / 2 + radius * Math.Sin(angle)));
        }).ToArray();
        if (count == 1)
            return positions;

        var neighbors = Enumerable.Range(0, count).Select(_ => new List<int>()).ToArray();
        foreach (var (from, to) in edges)
        {
            neighbors[from].Add(to);
            neighbors[to].Add(from);
        }

        var idealDistance = MathF.Sqrt(width * height / count) * 1.15f;
        var temperature = idealDistance * 0.3f;
        for (var iteration = 0; iteration < 120; iteration++)
        {
            var cellSize = idealDistance;
            var cells = new Dictionary<(int X, int Y), List<int>>();
            for (var index = 0; index < count; index++)
            {
                var cell = Cell(positions[index], cellSize);
                if (!cells.TryGetValue(cell, out var occupants))
                    cells[cell] = occupants = [];
                occupants.Add(index);
            }

            var next = new Vector2[count];
            for (var index = 0; index < count; index++)
            {
                var position = positions[index];
                var force = Vector2.Zero;
                var cell = Cell(position, cellSize);
                for (var x = cell.X - 2; x <= cell.X + 2; x++)
                for (var y = cell.Y - 2; y <= cell.Y + 2; y++)
                {
                    if (!cells.TryGetValue((x, y), out var occupants))
                        continue;
                    foreach (var other in occupants)
                    {
                        if (other == index)
                            continue;
                        var delta = position - positions[other];
                        var distanceSquared = Math.Max(delta.LengthSquared(), 0.01f);
                        if (distanceSquared > idealDistance * idealDistance * 16)
                            continue;
                        force += delta * (idealDistance * idealDistance / distanceSquared);
                    }
                }

                foreach (var other in neighbors[index])
                {
                    var delta = positions[other] - position;
                    var distance = Math.Max(delta.Length(), 0.01f);
                    force += delta / distance * (distance * distance / idealDistance);
                }

                force += (new Vector2(width / 2, height / 2) - position) * 0.012f;
                var forceLength = force.Length();
                if (forceLength > 0)
                    position += force / forceLength * Math.Min(forceLength, temperature);
                next[index] = new Vector2(Math.Clamp(position.X, 42, width - 42),
                    Math.Clamp(position.Y, 42, height - 42));
            }

            positions = next;
            temperature *= 0.965f;
        }

        return positions;
    }

    private static (int X, int Y) Cell(Vector2 point, float cellSize) =>
        ((int)MathF.Floor(point.X / cellSize), (int)MathF.Floor(point.Y / cellSize));

    private static string Fingerprint(IReadOnlyList<string> paths,
        IEnumerable<(int From, int To)> edges, float width, float height)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in paths)
            hash.AppendData(Encoding.UTF8.GetBytes(path + "\n"));
        foreach (var (from, to) in edges.OrderBy(edge => edge.From).ThenBy(edge => edge.To))
            hash.AppendData(Encoding.UTF8.GetBytes($"{from}:{to}\n"));
        hash.AppendData(Encoding.UTF8.GetBytes($"{width}:{height}"));
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
