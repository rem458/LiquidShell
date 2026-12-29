using System.Numerics;

namespace LiquidShell.Core.Festive;

/// <summary>Искра салюта.</summary>
/// <param name="Hue">Тон от 0 до 1.</param>
/// <param name="Life">Сколько ей осталось, секунды.</param>
public record struct Spark(Vector2 Place, Vector2 Speed, float Hue, float Life, float Span, bool IsRocket);

/// <summary>
/// Короткий салют: ракеты вылетают из одной точки вниз и в стороны и рассыпаются искрами.
/// Только расчёт движения, рисует его панель.
/// </summary>
public sealed class SparkShow(int seed)
{
    private const float Gravity = 150f;
    private const float Drag = 2.1f;

    private readonly Random _random = new(seed);
    private readonly List<Spark> _sparks = [];
    private Vector2 _source;
    private Vector2 _size;
    private float _next;
    private int _left;

    public IReadOnlyList<Spark> Sparks => _sparks;

    public bool IsOver => _left == 0 && _sparks.Count == 0;

    /// <param name="source">Откуда вылетают ракеты.</param>
    /// <param name="size">Размер места, в котором должен уместиться салют.</param>
    public void Start(Vector2 source, Vector2 size, int rockets)
    {
        _sparks.Clear();
        (_source, _size, _left, _next) = (source, size, rockets, 0f);
    }

    public void Advance(float seconds)
    {
        _next -= seconds;
        if (_left > 0 && _next <= 0f)
        {
            _left--;
            _next = 0.25f + (_random.NextSingle() * 0.4f);
            Launch();
        }

        for (var i = _sparks.Count - 1; i >= 0; i--)
        {
            var spark = _sparks[i];
            spark.Life -= seconds;
            if (spark.Life <= 0f)
            {
                _sparks.RemoveAt(i);
                if (spark.IsRocket)
                {
                    Burst(spark.Place, spark.Hue);
                }

                continue;
            }

            spark.Place += spark.Speed * seconds;
            if (!spark.IsRocket)
            {
                spark.Speed = (spark.Speed * MathF.Exp(-Drag * seconds)) + new Vector2(0f, Gravity * seconds);
            }

            _sparks[i] = spark;
        }
    }

    private void Launch()
    {
        var target = new Vector2(_size.X * (0.14f + (0.72f * _random.NextSingle())), _size.Y * (0.25f + (0.35f * _random.NextSingle())));
        const float flight = 0.55f;
        _sparks.Add(new Spark(_source, (target - _source) / flight, _random.NextSingle(), flight, flight, true));
    }

    private void Burst(Vector2 place, float hue)
    {
        var count = 58 + _random.Next(22);
        var strength = 330f + (190f * _random.NextSingle());
        for (var i = 0; i < count; i++)
        {
            var angle = (i + (_random.NextSingle() * 0.6f)) / count * MathF.Tau;
            var speed = strength * (0.35f + (0.65f * _random.NextSingle()));
            var life = 1f + (0.7f * _random.NextSingle());
            _sparks.Add(new Spark(
                place, new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * speed, (hue + (_random.NextSingle() * 0.08f)) % 1f, life, life, false));
        }
    }
}
