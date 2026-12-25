namespace LiquidShell.Core.Animation;

/// <summary>
/// Пружина с затуханием. Уравнение решается точно, а не шагами, поэтому движение
/// одинаково при 60 и 165 Гц и не «взрывается» после паузы в отрисовке.
/// </summary>
public sealed class Spring
{
    private readonly double _frequency;
    private readonly double _damping;

    /// <param name="value">Начальное значение.</param>
    /// <param name="response">Время отклика в секундах: меньше — резче.</param>
    /// <param name="damping">Затухание: 1 — без колебаний, меньше 1 — с отскоком.</param>
    public Spring(double value = 0, double response = 0.35, double damping = 0.8)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(response);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(damping);
        Value = Target = value;
        _frequency = 2 * Math.PI / response;
        _damping = damping;
    }

    public double Value { get; private set; }

    public double Velocity { get; private set; }

    public double Target { get; set; }

    /// <summary>Пружина остановилась, перерисовка не нужна.</summary>
    public bool IsSettled => Value == Target && Velocity == 0;

    /// <summary>Мгновенно переносит пружину в точку без анимации.</summary>
    public void Snap(double value)
    {
        Value = Target = value;
        Velocity = 0;
    }

    /// <summary>Отпускает пружину, которую вели вручную: движение продолжается с той же скоростью.</summary>
    public void Release(double target, double velocity) => (Target, Velocity) = (target, velocity);

    /// <summary>Продвигает движение на указанное время.</summary>
    /// <param name="seconds">Прошедшее время.</param>
    /// <param name="tolerance">Отклонение, которое считается незаметным.</param>
    public void Advance(double seconds, double tolerance = 0.001)
    {
        if (seconds <= 0 || IsSettled)
        {
            return;
        }

        var offset = Value - Target;
        double newOffset, newVelocity;

        if (_damping < 1)
        {
            // Колебания с затуханием
            var decay = _damping * _frequency;
            var angular = _frequency * Math.Sqrt(1 - (_damping * _damping));
            var sineFactor = (Velocity + (decay * offset)) / angular;
            var envelope = Math.Exp(-decay * seconds);
            var (sine, cosine) = Math.SinCos(angular * seconds);
            newOffset = envelope * ((offset * cosine) + (sineFactor * sine));
            newVelocity = (envelope * angular * ((sineFactor * cosine) - (offset * sine))) - (decay * newOffset);
        }
        else if (_damping == 1)
        {
            // Самое быстрое движение без колебаний
            var factor = Velocity + (_frequency * offset);
            var envelope = Math.Exp(-_frequency * seconds);
            newOffset = envelope * (offset + (factor * seconds));
            newVelocity = envelope * (Velocity - (_frequency * factor * seconds));
        }
        else
        {
            // Вязкое движение
            var root = _frequency * Math.Sqrt((_damping * _damping) - 1);
            var slow = (-_damping * _frequency) + root;
            var fast = (-_damping * _frequency) - root;
            var fastPart = ((slow * offset) - Velocity) / (slow - fast);
            var slowPart = offset - fastPart;
            var slowTerm = slowPart * Math.Exp(slow * seconds);
            var fastTerm = fastPart * Math.Exp(fast * seconds);
            newOffset = slowTerm + fastTerm;
            newVelocity = (slow * slowTerm) + (fast * fastTerm);
        }

        if (Math.Abs(newOffset) < tolerance && Math.Abs(newVelocity) < tolerance * _frequency)
        {
            Snap(Target);
            return;
        }

        Value = Target + newOffset;
        Velocity = newVelocity;
    }
}
