namespace StudyFlow.Services;

/// <summary>
/// Lluvia o naturaleza en PCM de 16 bits, estéreo intercalado. Se genera mientras suena, sin grabaciones ni archivos: no hay
/// bucle que se reconozca ni unión que se oiga. No es seguro entre hilos.
/// </summary>
public sealed class AmbientSoundGenerator
{
    public const int SampleRate = 44100;
    public const int Channels = 2;

    // Las intensidades cambian despacio: basta con recalcularlas cada pocas muestras.
    private const int ControlInterval = 64;
    private const double WarmUpSeconds = 2;

    private readonly Scene _scene;
    private int _untilControl;

    public AmbientSoundGenerator(BackgroundSound sound, int? seed = null)
    {
        var random = new FastRandom(seed ?? Random.Shared.Next());
        _scene = sound switch
        {
            BackgroundSound.Rain => new Rain(random),
            BackgroundSound.Nature => new Nature(random),
            _ => throw new ArgumentOutOfRangeException(nameof(sound))
        };
        // Los filtros arrancan en silencio: se descarta lo que tardan en llegar a su nivel.
        for (var i = 0; i < SampleRate * WarmUpSeconds; i++) Next();
    }

    /// <summary>Rellena el tramo siguiente, seguido del anterior (izquierda, derecha, izquierda…).</summary>
    public void Fill(Span<short> samples)
    {
        for (var i = 0; i + 1 < samples.Length; i += Channels)
        {
            var (left, right) = Next();
            samples[i] = ToSample(left);
            samples[i + 1] = ToSample(right);
        }
    }

    private (double Left, double Right) Next()
    {
        if (--_untilControl <= 0)
        {
            _untilControl = ControlInterval;
            _scene.Control();
        }
        return _scene.Next();
    }

    // Por encima de 0,7, un pico raro se redondea en vez de cortarse: nunca llega a 1.
    private static short ToSample(double value)
    {
        const double knee = 0.7;
        var size = Math.Abs(value);
        if (size > knee) value = Math.CopySign(knee + (1 - knee) * Math.Tanh((size - knee) / (1 - knee)), value);
        return (short)(value * (short.MaxValue - 1));
    }

    private abstract class Scene
    {
        /// <summary>Cambios lentos, una vez cada <see cref="ControlInterval"/> muestras.</summary>
        public abstract void Control();
        public abstract (double Left, double Right) Next();
    }

    /// <summary>
    /// Lluvia tranquila: un rumor grave y uno medio sin siseo, el repiqueteo de miles de gotas pequeñas y, de vez en cuando,
    /// una gota cercana con tono. Arrecia y afloja en decenas de segundos.
    /// </summary>
    private sealed class Rain(FastRandom random) : Scene
    {
        private const double Level = 1.12;
        private const double DropsPerSecond = 26;

        private readonly Side[] _sides = [new(random), new(random)];
        private readonly Drift _intensity = new(random, 9, 26), _tone = new(random, 14, 40);
        private readonly Voices _drops = new(40), _ticks = new(64);
        private readonly Echo _echo = new(0.62, 2600);
        private double _wash = 1, _body = 1, _patter = 1, _tickChance, _dropChance;

        public override void Control()
        {
            var intensity = _intensity.Next(ControlInterval);
            var tone = _tone.Next(ControlInterval);
            // Unos ±2 dB en total. Al arreciar crece más el repiqueteo que el rumor.
            _body = 0.88 + 0.24 * intensity;
            _wash = (0.72 + 0.42 * intensity) * (0.86 + 0.28 * tone);
            _patter = 0.80 + 0.40 * intensity;
            _tickChance = (380 + 340 * intensity) / SampleRate;
            _dropChance = DropsPerSecond * (0.5 + intensity) / SampleRate;
        }

        public override (double Left, double Right) Next()
        {
            if (random.Next() < _dropChance) AddDrop();
            // El repiqueteo: golpes mínimos, cada uno con su tono, su fuerza y su sitio.
            if (random.Next() < _tickChance)
            {
                var size = random.Next();
                _ticks.Add(850 * Math.Pow(5.6, random.Next()), rise: 0, amplitude: _patter * (0.03 + 0.34 * size * size * size * size),
                    attack: 0.0003, decay: random.Range(0.0007, 0.0030), pan: random.Range(-1, 1));
            }
            var (tickLeft, tickRight) = _ticks.Next();
            var (dropLeft, dropRight) = _drops.Next();
            var (echoLeft, echoRight) = _echo.Next(dropLeft, dropRight);
            return (Level * (_sides[0].Next(_body, _wash) + tickLeft + dropLeft + 0.5 * echoLeft),
                Level * (_sides[1].Next(_body, _wash) + tickRight + dropRight + 0.5 * echoRight));
        }

        private void AddDrop()
        {
            // Casi todas lejanas; pocas cerca.
            var near = random.Next() * random.Next();
            near *= near;
            // Una de cada siete cae en un charco: más grave y larga, y sube un poco de tono al cerrarse la burbuja.
            if (random.Next() < 0.14)
                _drops.Add(520 * Math.Pow(3.2, random.Next()), rise: random.Range(1, 5), amplitude: 0.06 + 0.15 * near,
                    attack: 0.003, decay: random.Range(0.016, 0.045), pan: random.Range(-0.85, 0.85));
            else
                _drops.Add(900 * Math.Pow(4.4, random.Next()), rise: random.Range(-4, 2), amplitude: 0.05 + 0.30 * near,
                    attack: 0.0008, decay: random.Range(0.003, 0.012), pan: random.Range(-0.95, 0.95));
        }

        // Cada canal tiene su propio ruido: solo comparten la intensidad, y la lluvia rodea en vez de sonar en el centro.
        private sealed class Side(FastRandom random)
        {
            private LowPass _low = new(210), _lowEdge = new(38), _mid = new(1900), _midEdge = new(320), _soft = new(4200);

            public double Next(double body, double wash)
            {
                var noise = random.Noise();
                var low = _low.Next(noise);
                var mid = _mid.Next(random.Noise());
                return body * 1.15 * (low - _lowEdge.Next(low)) + wash * 0.29 * _soft.Next(mid - _midEdge.Next(mid));
            }
        }
    }

    /// <summary>
    /// Claro de un bosque: brisa que mueve las hojas a rachas, un arroyo lejano a un lado y pájaros sueltos, cada uno en su
    /// sitio y con largos silencios irregulares entre frases.
    /// </summary>
    private sealed class Nature(FastRandom random) : Scene
    {
        private const double Level = 1.6;
        private const double BubblesPerSecond = 26;

        private readonly Side[] _sides = [new(random), new(random)];
        private readonly Drift _wind = new(random, 7, 22), _stream = new(random, 12, 30);
        private readonly Voices _bubbles = new(32);
        private readonly Birds _birds = new(random);
        private readonly Echo _echo = new(0.74, 3000);
        private double _bubbleChance, _streamLevel;

        public override void Control()
        {
            var wind = _wind.Next(ControlInterval);
            foreach (var side in _sides) side.Control(wind);
            var stream = _stream.Next(ControlInterval);
            _streamLevel = 0.75 + 0.4 * stream;
            _bubbleChance = BubblesPerSecond * (0.7 + 0.6 * stream) / SampleRate;
        }

        public override (double Left, double Right) Next()
        {
            // El arroyo queda algo a la derecha: burbujas de tono bajo, muy flojas y casi pegadas unas a otras.
            if (random.Next() < _bubbleChance)
                _bubbles.Add(420 * Math.Pow(3.6, random.Next()), rise: random.Range(1, 5), amplitude: 0.014 + 0.080 * random.Next() * random.Next(),
                    attack: 0.004, decay: random.Range(0.012, 0.04), pan: random.Range(0.05, 0.75));
            var (waterLeft, waterRight) = _bubbles.Next();
            var (birdLeft, birdRight, birdEcho) = _birds.Next();
            var (echoLeft, echoRight) = _echo.Next(0.5 * waterLeft + birdEcho, 0.5 * waterRight + birdEcho);
            return (Level * (_sides[0].Next(0.55 * _streamLevel) + _streamLevel * waterLeft + birdLeft + echoLeft),
                Level * (_sides[1].Next(_streamLevel) + _streamLevel * waterRight + birdRight + echoRight));
        }

        private sealed class Side(FastRandom random)
        {
            // La brisa llega a cada oído un poco distinta; el temblor de las hojas es más rápido.
            private readonly Drift _own = new(random, 2, 7), _flutter = new(random, 0.09, 0.32);
            private LowPass _air = new(420), _airSoft = new(900), _airEdge = new(55), _leaves = new(2900), _leavesEdge = new(1000), _leavesSoft = new(3600), _leavesTop = new(7000);
            private LowPass _water = new(820), _waterEdge = new(300);
            private LowPass _airGain = new(12), _leavesGain = new(12);
            private double _airTarget, _leavesTarget;

            public void Control(double wind)
            {
                var gust = 0.75 * wind + 0.25 * _own.Next(ControlInterval);
                _airTarget = 0.66 + 0.40 * gust;
                _leavesTarget = (0.12 + 0.55 * gust * gust) * (0.76 + 0.48 * _flutter.Next(ControlInterval));
                _air.SetFrequency(330 + 420 * gust);
            }

            public double Next(double water)
            {
                var air = _airSoft.Next(_air.Next(random.Noise()));
                var noise = random.Noise();
                var leaves = _leaves.Next(noise);
                var stream = _water.Next(random.Noise());
                return _airGain.Next(_airTarget) * 1.12 * (air - _airEdge.Next(air))
                    + _leavesGain.Next(_leavesTarget) * 0.32 * _leavesTop.Next(_leavesSoft.Next(leaves - _leavesEdge.Next(leaves)))
                    + water * 0.13 * (stream - _waterEdge.Next(stream));
            }
        }
    }

    /// <summary>
    /// Pájaros espaciados. Cuatro cantos distintos, cada uno desde su árbol: el lugar y la distancia no cambian durante toda
    /// la sesión, pero ninguna frase sale igual que la anterior.
    /// </summary>
    private sealed class Birds
    {
        private const double MinGap = 2.5, MeanGap = 7, MaxGap = 32;

        private readonly record struct Note(double Delay, double Length, double From, double To, double Bend, double Loudness);
        private sealed record Singer(double Pan, double Distance, double Volume, double Overtone, Func<FastRandom, List<Note>> Phrase);

        private readonly FastRandom _random;
        private readonly Singer[] _singers;
        private readonly Queue<Note> _notes = new();
        private Singer _singer;
        private Note _note;
        private LowPass _air = new(6000), _drift = new(9);
        private double _wait, _time = double.MaxValue, _phase, _left, _right;

        public Birds(FastRandom random)
        {
            _random = random;
            _singers =
            [
                new(-0.62, 0.35, 0.120, 0.10, Blackbird),
                new(0.48, 0.55, 0.100, 0.06, Tit),
                new(0.15, 0.80, 0.115, 0.05, Warbler),
                new(-0.30, 0.75, 0.140, 0.16, Dove)
            ];
            _singer = _singers[0];
            _wait = random.Range(3, 9);
        }

        /// <summary>Lo que llega directo a cada oído y lo que devuelve el bosque.</summary>
        public (double Left, double Right, double Echo) Next()
        {
            const double step = 1d / SampleRate;
            if (_time >= _note.Length)
            {
                if (_wait > 0)
                {
                    _wait -= step;
                    return (0, 0, 0);
                }
                if (!_notes.TryDequeue(out _note))
                {
                    StartPhrase();
                    return (0, 0, 0);
                }
                _time = -_note.Delay;
            }
            _time += step;
            if (_time < 0) return (0, 0, 0);
            if (_time >= _note.Length)
            {
                if (_notes.Count == 0) _wait = NextGap();
                return (0, 0, 0);
            }

            // Tono: de From a To con una curva, y un temblor mínimo que quita el aire de silbato electrónico.
            var x = _time / _note.Length;
            var glide = _note.From * Math.Pow(_note.To / _note.From, x) * (1 + _note.Bend * Math.Sin(Math.PI * x));
            var frequency = glide * (1 + 0.10 * _drift.Next(_random.Noise()));
            _phase += frequency * step;
            _phase -= Math.Floor(_phase);
            var angle = 2 * Math.PI * _phase;
            // Entra en el primer tercio de la nota y se apaga más despacio; sin esquinas.
            var envelope = x < 0.3 ? Math.Sin(Math.PI / 2 * x / 0.3) : Math.Cos(Math.PI / 2 * (x - 0.3) / 0.7);
            var tone = Math.Sin(angle) + _singer.Overtone * Math.Sin(2 * angle) + 0.3 * _singer.Overtone * Math.Sin(3 * angle);
            var sound = _air.Next(envelope * envelope * tone * _note.Loudness * _singer.Volume);
            var direct = 1 - 0.75 * _singer.Distance;
            return (sound * direct * _left, sound * direct * _right, sound * (0.20 + 0.55 * _singer.Distance));
        }

        private double NextGap()
        {
            // A veces el mismo pájaro repite pronto; normalmente pasan varios segundos y, de vez en cuando, medio minuto.
            var gap = MinGap - MeanGap * Math.Log(1 - _random.Next());
            return Math.Min(gap, MaxGap);
        }

        private void StartPhrase()
        {
            // La mitad de las veces sigue el mismo, como haría uno que está cantando.
            if (_random.Next() < 0.5) _singer = _singers[(int)(_random.Next() * _singers.Length)];
            _air.SetFrequency(7000 - 3800 * _singer.Distance);
            var angle = (_singer.Pan + 1) * Math.PI / 4;
            (_left, _right) = (Math.Cos(angle) * Math.Sqrt(2), Math.Sin(angle) * Math.Sqrt(2));
            var loudness = _random.Range(0.55, 1);
            foreach (var note in _singer.Phrase(_random)) _notes.Enqueue(note with { Loudness = note.Loudness * loudness });
        }

        // Mirlo: pocas notas aflautadas y graves, ligadas, con una coletilla más floja.
        private static List<Note> Blackbird(FastRandom random)
        {
            List<Note> notes = [];
            var pitch = random.Range(1750, 2150);
            for (var i = 3 + (int)(random.Next() * 3); i > 0; i--)
            {
                var next = Math.Clamp(pitch * random.Range(0.78, 1.28), 1500, 2700);
                notes.Add(new(random.Range(0.03, 0.11), random.Range(0.13, 0.34), pitch, next, random.Range(-0.05, 0.07), random.Range(0.7, 1)));
                pitch = next;
            }
            for (var i = (int)(random.Next() * 3); i > 0; i--)
                notes.Add(new(0.03, random.Range(0.05, 0.08), random.Range(2900, 3500), random.Range(2500, 3100), 0.04, 0.28));
            return notes;
        }

        // Carbonero: dos notas que se alternan, sin prisa.
        private static List<Note> Tit(FastRandom random)
        {
            List<Note> notes = [];
            var high = random.Range(3300, 3700);
            var low = high * random.Range(0.74, 0.82);
            for (var i = 2 + (int)(random.Next() * 3); i > 0; i--)
            {
                notes.Add(new(random.Range(0.07, 0.10), random.Range(0.10, 0.13), high * 1.03, high * 0.98, 0, 0.8));
                notes.Add(new(random.Range(0.03, 0.05), random.Range(0.14, 0.18), low * 1.02, low * 0.97, 0.01, 1));
            }
            return notes;
        }

        // Mosquitero: una cascada de notas cortas que baja y se va apagando.
        private static List<Note> Warbler(FastRandom random)
        {
            List<Note> notes = [];
            var count = 8 + (int)(random.Next() * 5);
            var pitch = random.Range(3900, 4400);
            for (var i = 0; i < count; i++)
            {
                var x = i / (double)count;
                notes.Add(new(0.03 + 0.04 * x, 0.07 + 0.08 * x, pitch * 1.06, pitch * 0.92, random.Range(-0.02, 0.02), Math.Sin(Math.PI * (0.18 + 0.75 * x))));
                pitch *= random.Range(0.93, 0.97);
            }
            return notes;
        }

        // Tórtola: arrullo grave de tres sílabas, muy lejano.
        private static List<Note> Dove(FastRandom random)
        {
            List<Note> notes = [];
            var pitch = random.Range(480, 540);
            for (var i = 1 + (int)(random.Next() * 3); i > 0; i--)
            {
                notes.Add(new(0.35, 0.22, pitch * 0.97, pitch, 0.02, 0.7));
                notes.Add(new(0.07, 0.48, pitch * 1.02, pitch * 1.05, 0.05, 1));
                notes.Add(new(0.12, 0.30, pitch, pitch * 0.94, 0.01, 0.75));
            }
            return notes;
        }
    }

    /// <summary>Gotas y burbujas: senos que suben un poco de tono y se apagan. Con todas ocupadas, la nueva se pierde.</summary>
    private sealed class Voices(int capacity)
    {
        private struct Voice
        {
            public double Phase, Step, Growth, Level, Decay, Attack, AttackStep, Left, Right;
        }

        private readonly Voice[] _voices = new Voice[capacity];
        private int _count;

        /// <param name="rise">Cuánto sube el tono por segundo, en veces.</param>
        /// <param name="pan">De -1 (izquierda) a 1 (derecha).</param>
        public void Add(double frequency, double rise, double amplitude, double attack, double decay, double pan)
        {
            if (_count == _voices.Length) return;
            var angle = (pan + 1) * Math.PI / 4;
            _voices[_count++] = new Voice
            {
                Step = 2 * Math.PI * frequency / SampleRate, Growth = 1 + rise / SampleRate, Level = amplitude,
                Decay = Math.Exp(-1 / (decay * SampleRate)), AttackStep = 1 / (attack * SampleRate),
                Left = Math.Cos(angle), Right = Math.Sin(angle)
            };
        }

        public (double Left, double Right) Next()
        {
            double left = 0, right = 0;
            for (var i = _count - 1; i >= 0; i--)
            {
                ref var voice = ref _voices[i];
                voice.Phase += voice.Step;
                voice.Step *= voice.Growth;
                if (voice.Attack < 1) voice.Attack = Math.Min(1, voice.Attack + voice.AttackStep);
                else voice.Level *= voice.Decay;
                var value = Math.Sin(voice.Phase) * voice.Level * voice.Attack;
                left += value * voice.Left;
                right += value * voice.Right;
                if (voice.Level < 1e-4) voice = _voices[--_count];
            }
            return (left, right);
        }
    }

    /// <summary>Reverberación corta y apagada: cuatro retardos que se realimentan entre sí. Da distancia sin metal.</summary>
    private sealed class Echo(double feedback, double damping)
    {
        private readonly double[][] _lines = [new double[1487], new double[2143], new double[2741], new double[3533]];
        private readonly int[] _at = new int[4];
        private LowPass _a = new(damping), _b = new(damping), _c = new(damping), _d = new(damping);

        public (double Left, double Right) Next(double left, double right)
        {
            var a = _a.Next(_lines[0][_at[0]]);
            var b = _b.Next(_lines[1][_at[1]]);
            var c = _c.Next(_lines[2][_at[2]]);
            var d = _d.Next(_lines[3][_at[3]]);
            var gain = feedback / 2;
            Write(0, left + gain * (a + b + c + d));
            Write(1, right + gain * (a - b + c - d));
            Write(2, left + gain * (a + b - c - d));
            Write(3, right + gain * (a - b - c + d));
            return (0.6 * (a + c), 0.6 * (b + d));
        }

        private void Write(int line, double value)
        {
            _lines[line][_at[line]] = value;
            if (++_at[line] == _lines[line].Length) _at[line] = 0;
        }
    }

    /// <summary>Valor de 0 a 1 que va sin esquinas de un punto al azar a otro, con tramos de duración también al azar.</summary>
    private sealed class Drift(FastRandom random, double minSeconds, double maxSeconds)
    {
        private double _from = random.Next(), _to = random.Next(), _position, _length = SampleRate * random.Range(minSeconds, maxSeconds);

        public double Next(int samples)
        {
            _position += samples;
            if (_position >= _length)
            {
                (_from, _to) = (_to, random.Next());
                _position -= _length;
                _length = SampleRate * random.Range(minSeconds, maxSeconds);
            }
            var x = Math.Min(1, _position / _length);
            return _from + (_to - _from) * x * x * (3 - 2 * x);
        }
    }

    private struct LowPass(double frequency)
    {
        private double _factor = Factor(frequency), _value;

        public double Next(double input) => _value += _factor * (input - _value);
        public void SetFrequency(double value) => _factor = Factor(value);
        private static double Factor(double frequency) => 1 - Math.Exp(-2 * Math.PI * frequency / SampleRate);
    }

    /// <summary>xorshift64*: hacen falta varios números por muestra y <see cref="Random"/> con semilla es bastante más lento.</summary>
    private sealed class FastRandom(int seed)
    {
        private ulong _state = ((ulong)(uint)seed + 1) * 0x9E3779B97F4A7C15;

        /// <summary>De 0 a 1, sin llegar a 1.</summary>
        public double Next()
        {
            _state ^= _state >> 12;
            _state ^= _state << 25;
            _state ^= _state >> 27;
            return ((_state * 0x2545F4914F6CDD1D) >> 11) * (1d / (1UL << 53));
        }

        public double Noise() => Next() * 2 - 1;
        public double Range(double from, double to) => from + (to - from) * Next();
    }
}
