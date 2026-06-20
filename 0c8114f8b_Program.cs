using System;
using System.Collections;
using System.Collections.Generic;
using Raylib_cs;
using System.Numerics;

namespace MyNewApp
{
    enum GameState { Flying, PlanetApproach, Landing, Upgrading, GameOver }

    class Program
    {
        private struct Obstacle
        {
            public Vector3 Position;
            public float Radius;
            public Color MainColor;
            public Color WireColor;
            public float RotationSpeed;
            public float CurrentRotation;
            public float Health;
        }

        private struct Star
        {
            public Vector3 Position;
            public float SpeedModifier;
        }

        private struct Laser
        {
            public Vector3 Position;
            public bool Active;
            public bool FromWingLeft;
            public Vector3 PrevPosition;
        }

        private struct Particle
        {
            public Vector3 Position;
            public Vector3 Velocity;
            public Color MainColor;
            public float Lifetime;
            public float MaxLifetime;
            public bool Active;
        }

        private static float CustomLerp(float start, float end, float amount)
        {
            return start + (end - start) * amount;
        }

        private const string ScreenShaderCode = @"#version 330
            in vec2 fragTexCoord;
            in vec4 fragColor;
            out vec4 finalColor;
            uniform sampler2D texture0;
            uniform vec4 colDiffuse;
            uniform float time;
            uniform float hitFlash;

            void main() {
                vec4 texel = texture(texture0, fragTexCoord);

                vec2 uv = fragTexCoord - 0.5;
                float vgn = 1.0 - dot(uv, uv) * 1.3;
                float scanline = 0.95 + 0.05 * sin(fragTexCoord.y * 720.0 * 3.14159);

                vec3 rgb = texel.rgb * vgn * scanline;
                if (max(rgb.r, max(rgb.g, rgb.b)) > 0.6) rgb *= 1.18;
                rgb = mix(rgb, vec3(1.0, 0.0, 0.0), hitFlash * 0.35);

                finalColor = vec4(rgb, texel.a) * fragColor * colDiffuse;
            }";

        static void Main(string[] args)
        {
            const int screenWidth  = 1280;
            const int screenHeight = 720;

            Raylib.SetConfigFlags(ConfigFlags.Msaa4xHint);
            Raylib.InitWindow(screenWidth, screenHeight, "STARFIGHTER VELOCITY: TOTAL OVERDRIVE");
            Raylib.SetTargetFPS(60);

            // --- AUDIO ---
            Raylib.InitAudioDevice();

            static unsafe Sound MakeTone(float frequency, float durationSec, float volume, bool square = false, bool sawtooth = false, float pitchShift = 1.0f)
            {
                int sampleRate    = 22050;
                int sampleCount   = (int)(sampleRate * durationSec);
                int subChunk2Size = sampleCount * 2;
                int chunkSize     = 36 + subChunk2Size;
                byte[] wavBytes   = new byte[44 + subChunk2Size];

                wavBytes[0] = 0x52; wavBytes[1] = 0x49; wavBytes[2] = 0x46; wavBytes[3] = 0x46;
                BitConverter.GetBytes(chunkSize).CopyTo(wavBytes, 4);
                wavBytes[8]  = 0x57; wavBytes[9]  = 0x41; wavBytes[10] = 0x56; wavBytes[11] = 0x45;
                wavBytes[12] = 0x66; wavBytes[13] = 0x6D; wavBytes[14] = 0x74; wavBytes[15] = 0x20;
                BitConverter.GetBytes(16).CopyTo(wavBytes, 16);
                BitConverter.GetBytes((short)1).CopyTo(wavBytes, 20);
                BitConverter.GetBytes((short)1).CopyTo(wavBytes, 22);
                BitConverter.GetBytes(sampleRate).CopyTo(wavBytes, 24);
                BitConverter.GetBytes(sampleRate * 2).CopyTo(wavBytes, 28);
                BitConverter.GetBytes((short)2).CopyTo(wavBytes, 32);
                BitConverter.GetBytes((short)16).CopyTo(wavBytes, 34);
                wavBytes[36] = 0x64; wavBytes[37] = 0x61; wavBytes[38] = 0x74; wavBytes[39] = 0x61;
                BitConverter.GetBytes(subChunk2Size).CopyTo(wavBytes, 40);

                float freq = frequency * pitchShift;
                for (int i = 0; i < sampleCount; i++)
                {
                    float t   = (float)i / sampleRate;
                    float val = sawtooth
                        ? 2.0f * (t * freq - MathF.Floor(t * freq + 0.5f))
                        : (square
                            ? (MathF.Sin(2.0f * MathF.PI * freq * t) >= 0 ? 1.0f : -1.0f)
                            : MathF.Sin(2.0f * MathF.PI * freq * t));

                    float fade   = i > sampleCount * 0.9f
                        ? 1.0f - (float)(i - sampleCount * 0.9f) / (sampleCount * 0.1f)
                        : 1.0f;
                    short sample  = (short)(val * fade * volume * short.MaxValue);
                    int   pos     = 44 + (i * 2);
                    wavBytes[pos]     = (byte)(sample & 0xFF);
                    wavBytes[pos + 1] = (byte)((sample >> 8) & 0xFF);
                }
                return Raylib.LoadSoundFromWave(Raylib.LoadWaveFromMemory(".wav", wavBytes));
            }

            Sound rumbleSound    = MakeTone(60.0f,   2.5f,  0.45f);
            Sound stingSound     = MakeTone(880.0f,  0.8f,  0.28f, sawtooth: true);
            Sound droneSound     = MakeTone(110.0f,  6.5f,  0.14f, square: true);
            Sound laserSound     = MakeTone(620.0f,  0.12f, 0.22f, sawtooth: true);
            Sound laserHighSound = MakeTone(620.0f,  0.12f, 0.22f, sawtooth: true, pitchShift: 1.5f);
            Sound explodeSound   = MakeTone(90.0f,   0.4f,  0.35f, square: true);
            Sound hullHitSound   = MakeTone(180.0f,  0.25f, 0.4f,  square: true);
            Sound nitroSound     = MakeTone(300.0f,  0.3f,  0.2f,  square: true, pitchShift: 1.2f);

            // --- SHADER ---
            Shader          screenShader  = Raylib.LoadShaderFromMemory(null, ScreenShaderCode);
            int             timeLoc       = Raylib.GetShaderLocation(screenShader, "time");
            int             hitFlashLoc   = Raylib.GetShaderLocation(screenShader, "hitFlash");
            RenderTexture2D targetCanvas  = Raylib.LoadRenderTexture(screenWidth, screenHeight);

            // --- GAME VARIABLES ---
            GameState currentState     = GameState.Flying;
            int   score                = 0;
            int   highScore            = 0;
            float survivalTime         = 0.0f;
            int   killStreak           = 0;
            float streakTimer          = 0.0f;
            float totalElapsedGameTime = 0.0f;

            float hitFlashTimer            = 0.0f;
            const float HIT_FLASH_DURATION = 0.3f;
            float controlsTimer            = 5.0f;

            float shipArmor          = 100.0f;
            float shipLengthModifier = 0.0f;
            bool  hasRamp            = false;
            int   upgradeTokens      = 0;

            // Nitro
            float maxNitro           = 100.0f;
            float currentNitro       = 100.0f;
            int   nitroLevel         = 1;
            bool  isBoosting         = false;
            bool  wasBoostingLastFrame = false;
            float nitroRechargeRate  = 12.0f;

            // Difficulty
            float difficultyTimer    = 0.0f;
            float difficultyScale    = 1.0f;

            // Planet
            int     planetLevel      = 1;
            int     nextPlanetScore  = 10000;
            bool    planetActive     = false;
            Vector3 planetPosition   = Vector3.Zero;
            float   currentPlanetSize = 60.0f;

            // Ship physics
            Vector3 shipPosition     = new Vector3(0.0f, 0.0f, 20.0f);
            Vector3 targetVelocity   = Vector3.Zero;
            Vector3 currentVelocity  = Vector3.Zero;

            float baseForwardSpeed   = 66.0f;
            float forwardSpeed       = 66.0f;
            float strafeSpeed        = 52.0f;
            float smoothFactor       = 14.5f;
            float shipRoll           = 0.0f;
            float shipPitch          = 0.0f;
            float currentFOV         = 70.0f;

            // Engine trail
            const int trailLength    = 12;
            Vector3[] engineTrail    = new Vector3[trailLength];
            int       trailIndex     = 0;

            // Lasers
            const int maxLasers      = 20;
            Laser[]   lasers         = new Laser[maxLasers];
            float     fireCooldown   = 0.0f;
            bool      alternateWing  = false;

            // Particles
            const int  maxParticles  = 150;
            Particle[] particles     = new Particle[maxParticles];
            Random     rand          = new Random(1337);

            Action<Vector3, Color, int> SpawnExplosion = (pos, color, count) => {
                int spawned = 0;
                for (int i = 0; i < maxParticles; i++)
                {
                    if (!particles[i].Active)
                    {
                        particles[i].Active      = true;
                        particles[i].Position    = pos;
                        particles[i].Velocity    = new Vector3(
                            (float)(rand.NextDouble() - 0.5) * 35.0f,
                            (float)(rand.NextDouble() - 0.5) * 35.0f,
                            (float)(rand.NextDouble() - 0.5) * 35.0f
                        );
                        particles[i].MainColor   = color;
                        float lt                 = (float)rand.NextDouble() * 0.6f + 0.2f;
                        particles[i].Lifetime    = lt;
                        particles[i].MaxLifetime = lt;
                        spawned++;
                        if (spawned >= count) break;
                    }
                }
            };

            // Cutscene
            float   cutsceneTimer       = 0.0f;
            const float CUTSCENE_DURATION = 6.5f;
            float   screenShake         = 0.0f;
            float   cutsceneCamZoom     = 70.0f;
            Vector3 cutsceneCamPos      = Vector3.Zero;
            Vector3 cutsceneCamTarget   = Vector3.Zero;
            bool    cutsceneInitialized = false;
            bool    stingPlayed         = false;
            Random  shakeRand           = new Random();

            // Obstacles
            const int  maxObstacles = 55;
            Obstacle[] obstacles    = new Obstacle[maxObstacles];

            Action ResetObstacles = () => {
                for (int i = 0; i < maxObstacles; i++)
                {
                    obstacles[i] = new Obstacle {
                        Position = new Vector3(
                            (float)rand.NextDouble() * 84.0f - 42.0f,
                            (float)rand.NextDouble() * 54.0f - 27.0f,
                            shipPosition.Z - ((float)rand.NextDouble() * 240.0f + 50.0f)
                        ),
                        Radius          = (float)rand.NextDouble() * 4.5f + 1.2f,
                        MainColor       = new Color(rand.Next(40, 70), rand.Next(35, 45), rand.Next(40, 50), 255),
                        WireColor       = new Color(0, rand.Next(160, 240), rand.Next(200, 255), 255),
                        RotationSpeed   = (float)rand.NextDouble() * 50.0f - 25.0f,
                        CurrentRotation = (float)rand.NextDouble() * 360.0f,
                        Health          = 20.0f
                    };
                }
            };
            ResetObstacles();

            for (int i = 0; i < trailLength; i++)
                engineTrail[i] = shipPosition;

            // Stars
            const int maxStars = 150;
            Star[] spaceDust = new Star[maxStars];
            for (int i = 0; i < maxStars; i++)
            {
                spaceDust[i] = new Star {
                    Position = new Vector3(
                        (float)rand.NextDouble() * 110.0f - 55.0f,
                        (float)rand.NextDouble() * 70.0f  - 35.0f,
                        (float)rand.NextDouble() * -220.0f
                    ),
                    SpeedModifier = (float)rand.NextDouble() * 1.6f + 0.4f
                };
            }

            // ==========================================
            // MAIN LOOP
            // ==========================================
            while (!Raylib.WindowShouldClose())
            {
                float deltaTime = Raylib.GetFrameTime();
                totalElapsedGameTime += deltaTime;
                if (controlsTimer > 0) controlsTimer -= deltaTime;

                // Particles
                for (int i = 0; i < maxParticles; i++)
                {
                    if (particles[i].Active)
                    {
                        particles[i].Position += particles[i].Velocity * deltaTime;
                        particles[i].Velocity *= 0.92f;
                        particles[i].Lifetime -= deltaTime;
                        if (particles[i].Lifetime <= 0) particles[i].Active = false;
                    }
                }

                // Kill streak decay
                if (killStreak > 0) { streakTimer -= deltaTime; if (streakTimer <= 0) killStreak = 0; }

                // Hit flash decay
                if (hitFlashTimer > 0) hitFlashTimer -= deltaTime;

                // ==========================================
                // LOGIC
                // ==========================================
                if (currentState == GameState.Flying)
                {
                    survivalTime    += deltaTime;
                    difficultyTimer += deltaTime;

                    difficultyScale  = Math.Clamp(1.0f + (difficultyTimer / 30.0f) * 0.25f, 1.0f, 3.5f);
                    baseForwardSpeed = 66.0f + (difficultyScale - 1.0f) * 18.0f;

                    int multi = 1 + (killStreak / 4) + (isBoosting ? 1 : 0);
                    score    += (int)(deltaTime * 80 * multi * difficultyScale);

                    // Planet trigger
                    if (score >= nextPlanetScore && !planetActive)
                    {
                        planetActive   = true;
                        float distance = 850.0f + (planetLevel * 450.0f);
                        planetPosition = new Vector3(0, 0, shipPosition.Z - distance);
                    }

                    // Cutscene trigger
                    if (planetActive && (shipPosition.Z - planetPosition.Z) < 350.0f)
                    {
                        currentState        = GameState.PlanetApproach;
                        cutsceneTimer       = 0.0f;
                        cutsceneInitialized = false;
                        stingPlayed         = false;
                        isBoosting          = false;
                    }

                    // --- NITRO ---
                    bool boostPressed = Raylib.IsKeyDown(KeyboardKey.LeftShift);
                    if (boostPressed && currentNitro > 0)
                    {
                        if (!wasBoostingLastFrame) Raylib.PlaySound(nitroSound);
                        isBoosting   = true;
                        forwardSpeed = baseForwardSpeed * 1.9f;
                        currentNitro -= 28.0f * deltaTime;
                        currentFOV   = CustomLerp(currentFOV, 90.0f, 8.0f * deltaTime);
                    }
                    else
                    {
                        isBoosting   = false;
                        forwardSpeed = baseForwardSpeed;
                        currentFOV   = CustomLerp(currentFOV, 70.0f, 6.0f * deltaTime);
                        currentNitro = Math.Min(currentNitro + nitroRechargeRate * deltaTime, maxNitro);
                    }
                    wasBoostingLastFrame = isBoosting;
                    currentNitro = Math.Clamp(currentNitro, 0, maxNitro);

                    // --- WEAPONS ---
                    if (fireCooldown > 0) fireCooldown -= deltaTime;
                    if (Raylib.IsKeyDown(KeyboardKey.Space) && fireCooldown <= 0)
                    {
                        fireCooldown = Math.Max(0.16f - (killStreak * 0.008f), 0.07f);
                        for (int i = 0; i < maxLasers; i++)
                        {
                            if (!lasers[i].Active)
                            {
                                lasers[i].Active       = true;
                                lasers[i].FromWingLeft = alternateWing;
                                lasers[i].Position     = shipPosition + new Vector3(alternateWing ? -2.0f : 2.0f, -0.1f, -2.0f);
                                lasers[i].PrevPosition = lasers[i].Position;
                                alternateWing          = !alternateWing;
                                Raylib.PlaySound(killStreak >= 8 ? laserHighSound : laserSound);
                                break;
                            }
                        }
                    }

                    // Move lasers
                    for (int i = 0; i < maxLasers; i++)
                    {
                        if (lasers[i].Active)
                        {
                            lasers[i].PrevPosition = lasers[i].Position;
                            lasers[i].Position.Z  -= 280.0f * deltaTime;
                            if (lasers[i].Position.Z < shipPosition.Z - 300.0f)
                                lasers[i].Active = false;
                        }
                    }

                    // --- MOVEMENT ---
                    targetVelocity.X = 0.0f; targetVelocity.Y = 0.0f;
                    if (Raylib.IsKeyDown(KeyboardKey.A)) targetVelocity.X = -strafeSpeed;
                    if (Raylib.IsKeyDown(KeyboardKey.D)) targetVelocity.X =  strafeSpeed;
                    if (Raylib.IsKeyDown(KeyboardKey.W)) targetVelocity.Y =  strafeSpeed;
                    if (Raylib.IsKeyDown(KeyboardKey.S)) targetVelocity.Y = -strafeSpeed;

                    currentVelocity.X = CustomLerp(currentVelocity.X, targetVelocity.X, smoothFactor * deltaTime);
                    currentVelocity.Y = CustomLerp(currentVelocity.Y, targetVelocity.Y, smoothFactor * deltaTime);

                    shipRoll  = CustomLerp(shipRoll,  -currentVelocity.X * 0.5f, 10.0f * deltaTime);
                    shipPitch = CustomLerp(shipPitch,  currentVelocity.Y * 0.4f, 10.0f * deltaTime);

                    shipPosition.X += currentVelocity.X * deltaTime;
                    shipPosition.Y += currentVelocity.Y * deltaTime;
                    shipPosition.Z -= forwardSpeed * deltaTime;

                    shipPosition.X = Math.Clamp(shipPosition.X, -45.0f, 45.0f);
                    shipPosition.Y = Math.Clamp(shipPosition.Y, -28.0f, 28.0f);

                    // Engine trail
                    if ((int)(totalElapsedGameTime * 60) % 2 == 0)
                    {
                        engineTrail[trailIndex % trailLength] = shipPosition + new Vector3(0, 0, 1.5f + shipLengthModifier / 2);
                        trailIndex++;
                    }

                    // --- OBSTACLES ---
                    float spawnRange = 240.0f + difficultyScale * 20.0f;
                    for (int i = 0; i < maxObstacles; i++)
                    {
                        obstacles[i].CurrentRotation += obstacles[i].RotationSpeed * deltaTime * difficultyScale;

                        if (obstacles[i].Position.Z > shipPosition.Z + 20.0f)
                        {
                            obstacles[i].Position.Z = shipPosition.Z - spawnRange;
                            obstacles[i].Position.X = (float)rand.NextDouble() * 84.0f - 42.0f;
                            obstacles[i].Position.Y = (float)rand.NextDouble() * 54.0f - 27.0f;
                            obstacles[i].Health     = 20.0f;
                            obstacles[i].Radius     = ((float)rand.NextDouble() * 4.5f + 1.2f) * Math.Min(difficultyScale, 1.6f);
                        }

                        // Laser hits obstacle
                        for (int l = 0; l < maxLasers; l++)
                        {
                            if (lasers[l].Active && Vector3.Distance(lasers[l].Position, obstacles[i].Position) < obstacles[i].Radius + 0.5f)
                            {
                                lasers[l].Active    = false;
                                obstacles[i].Health -= 10.0f;
                                SpawnExplosion(lasers[l].Position, obstacles[i].WireColor, 4);

                                if (obstacles[i].Health <= 0)
                                {
                                    SpawnExplosion(obstacles[i].Position, obstacles[i].WireColor, 12);
                                    Raylib.PlaySound(explodeSound);
                                    killStreak++;
                                    streakTimer  = 4.0f;
                                    score       += (int)(100 * (1 + killStreak / 4));
                                    obstacles[i].Position.Z = shipPosition.Z - spawnRange;
                                    obstacles[i].Health     = 20.0f;
                                }
                            }
                        }

                        // Ship collision
                        float dist            = Vector3.Distance(shipPosition, obstacles[i].Position);
                        float collisionRadius = hasRamp ? obstacles[i].Radius * 0.55f : obstacles[i].Radius + 1.2f;
                        if (dist < collisionRadius)
                        {
                            shipArmor     -= 25.0f;
                            hitFlashTimer  = HIT_FLASH_DURATION;
                            Raylib.PlaySound(hullHitSound);
                            SpawnExplosion(obstacles[i].Position, Color.Orange, 8);
                            obstacles[i].Position.Z = shipPosition.Z - spawnRange;
                            if (shipArmor <= 0) currentState = GameState.GameOver;
                        }
                    }

                    if (score > highScore) highScore = score;
                }
                else if (currentState == GameState.PlanetApproach)
                {
                    cutsceneTimer += deltaTime;

                    if (!cutsceneInitialized)
                    {
                        cutsceneInitialized = true;
                        Raylib.PlaySound(rumbleSound);
                        Raylib.PlaySound(droneSound);
                    }

                    float t = cutsceneTimer / CUTSCENE_DURATION;
                    shipPosition.Z -= forwardSpeed * deltaTime;

                    if (t < 0.3f)
                    {
                        float p           = t / 0.3f;
                        cutsceneCamPos    = new Vector3(shipPosition.X * 0.85f, shipPosition.Y * 0.85f + 4.5f + CustomLerp(0, 12.0f, p), shipPosition.Z + CustomLerp(12.0f, 28.0f, p));
                        cutsceneCamTarget = new Vector3(CustomLerp(shipPosition.X, planetPosition.X, p * 0.4f), CustomLerp(shipPosition.Y, planetPosition.Y - 10.0f, p), shipPosition.Z - 20.0f);
                        cutsceneCamZoom   = CustomLerp(70.0f, 55.0f, p);
                        screenShake       = 0.0f;
                    }
                    else if (t < 0.5f)
                    {
                        float p = (t - 0.3f) / 0.2f;
                        if (!stingPlayed) { Raylib.PlaySound(stingSound); stingPlayed = true; }
                        screenShake       = CustomLerp(8.0f, 0.0f, p);
                        float sx          = (float)(shakeRand.NextDouble() - 0.5) * screenShake;
                        float sy          = (float)(shakeRand.NextDouble() - 0.5) * screenShake;
                        cutsceneCamPos    = new Vector3(shipPosition.X * 0.85f + sx, shipPosition.Y * 0.85f + 16.5f + sy, shipPosition.Z + 28.0f);
                        cutsceneCamTarget = planetPosition;
                        cutsceneCamZoom   = CustomLerp(55.0f, 85.0f, p);
                    }
                    else if (t < 0.85f)
                    {
                        float p           = (t - 0.5f) / 0.35f;
                        screenShake       = 0.0f;
                        cutsceneCamPos    = new Vector3(CustomLerp(shipPosition.X * 0.85f, planetPosition.X, p * 0.3f), CustomLerp(shipPosition.Y * 0.85f + 16.5f, planetPosition.Y + 20.0f, p), CustomLerp(shipPosition.Z + 28.0f, planetPosition.Z + 120.0f, p));
                        cutsceneCamTarget = planetPosition;
                        cutsceneCamZoom   = CustomLerp(85.0f, 45.0f, p);
                    }
                    else
                    {
                        cutsceneCamPos    = new Vector3(planetPosition.X, planetPosition.Y + 20.0f, planetPosition.Z + 120.0f);
                        cutsceneCamTarget = planetPosition;
                        cutsceneCamZoom   = 45.0f;
                    }

                    if (cutsceneTimer >= CUTSCENE_DURATION)
                    {
                        currentState      = GameState.Landing;
                        planetActive      = false;
                        nextPlanetScore   = score + 15000 + (planetLevel * 5000);
                        planetLevel++;
                        currentPlanetSize += 25.0f;
                        Raylib.StopSound(droneSound);
                    }
                }
                else if (currentState == GameState.Landing)
                {
                    if (Raylib.IsKeyPressed(KeyboardKey.Enter))
                    {
                        upgradeTokens++;
                        currentState = GameState.Upgrading;
                    }
                }
                else if (currentState == GameState.Upgrading)
                {
                    if (upgradeTokens > 0)
                    {
                        if (Raylib.IsKeyPressed(KeyboardKey.A)) { shipArmor = Math.Min(shipArmor + 50, 100); upgradeTokens--; }
                        if (Raylib.IsKeyPressed(KeyboardKey.L)) { shipLengthModifier += 1.0f; upgradeTokens--; }
                        if (Raylib.IsKeyPressed(KeyboardKey.B)) { nitroLevel++; maxNitro += 50.0f; nitroRechargeRate += 5.0f; upgradeTokens--; }
                        if (Raylib.IsKeyPressed(KeyboardKey.R)) { hasRamp = true; upgradeTokens--; }
                    }
                    if (Raylib.IsKeyPressed(KeyboardKey.Space))
                    {
                        currentState = GameState.Flying;
                        currentNitro = maxNitro;
                        ResetObstacles();
                    }
                }
                else if (currentState == GameState.GameOver)
                {
                    if (Raylib.IsKeyPressed(KeyboardKey.R))
                    {
                        shipPosition       = new Vector3(0.0f, 0.0f, 20.0f);
                        survivalTime       = 0.0f; score = 0; killStreak = 0;
                        shipArmor          = 100.0f; shipLengthModifier = 0.0f;
                        hasRamp            = false; upgradeTokens = 0;
                        maxNitro           = 100.0f; currentNitro = 100.0f; nitroLevel = 1;
                        nitroRechargeRate  = 12.0f;
                        planetLevel        = 1; currentPlanetSize = 60.0f;
                        nextPlanetScore    = 10000; planetActive = false;
                        difficultyTimer    = 0.0f; difficultyScale = 1.0f; baseForwardSpeed = 66.0f;
                        hitFlashTimer      = 0.0f;
                        for (int i = 0; i < trailLength; i++) engineTrail[i] = shipPosition;
                        currentState       = GameState.Flying;
                        ResetObstacles();
                    }
                }

                // ==========================================
                // RENDER PIPELINE
                // ==========================================
                Camera3D camera = (currentState == GameState.PlanetApproach)
                    ? new Camera3D(cutsceneCamPos, cutsceneCamTarget, Vector3.UnitY, cutsceneCamZoom, CameraProjection.Perspective)
                    : new Camera3D(
                        new Vector3(shipPosition.X * 0.85f, shipPosition.Y * 0.85f + 4.5f, shipPosition.Z + 12.0f),
                        new Vector3(shipPosition.X, shipPosition.Y, shipPosition.Z - 20.0f),
                        Vector3.UnitY, currentFOV, CameraProjection.Perspective);

                float hitFlashValue = Math.Clamp(hitFlashTimer / HIT_FLASH_DURATION, 0f, 1f);
                Raylib.SetShaderValue(screenShader, timeLoc,     totalElapsedGameTime, ShaderUniformDataType.Float);
                Raylib.SetShaderValue(screenShader, hitFlashLoc, hitFlashValue,        ShaderUniformDataType.Float);

                // --- PASS 1: OFFSCREEN CANVAS ---
                Raylib.BeginTextureMode(targetCanvas);

                float nebR = (MathF.Sin(totalElapsedGameTime * 0.05f) * 0.5f + 0.5f) * 8f;
                float nebB = (MathF.Cos(totalElapsedGameTime * 0.07f) * 0.5f + 0.5f) * 14f;
                Raylib.ClearBackground(new Color((int)nebR, 3, (int)(8 + nebB), 255));

                if (currentState != GameState.Upgrading)
                {
                    Raylib.BeginMode3D(camera);

                    // Stars
                    for (int i = 0; i < maxStars; i++)
                    {
                        float starSpeedFactor = isBoosting ? 2.8f : 1.0f;
                        spaceDust[i].Position.Z += (forwardSpeed * 0.12f * spaceDust[i].SpeedModifier * (starSpeedFactor - 1.0f)) * deltaTime;

                        if (spaceDust[i].Position.Z > shipPosition.Z + 10.0f)
                        {
                            spaceDust[i].Position.Z = shipPosition.Z - 220.0f;
                            spaceDust[i].Position.X = (float)rand.NextDouble() * 110.0f - 55.0f;
                            spaceDust[i].Position.Y = (float)rand.NextDouble() * 70.0f  - 35.0f;
                        }
                        Vector3 starEnd = spaceDust[i].Position + new Vector3(0, 0, isBoosting ? 15.0f : 4.0f);
                        Raylib.DrawLine3D(spaceDust[i].Position, starEnd, isBoosting ? Color.SkyBlue : new Color(40, 60, 120, 255));
                    }

                    // Engine trail
                    for (int i = 0; i < trailLength - 1; i++)
                    {
                        int   idx1  = (trailIndex + i)     % trailLength;
                        int   idx2  = (trailIndex + i + 1) % trailLength;
                        float alpha = (float)i / trailLength;
                        Color tc    = isBoosting
                            ? new Color(0, (int)(150 * alpha), 255, (int)(120 * alpha))
                            : new Color(255, (int)(100 * alpha), 0, (int)(100 * alpha));
                        Raylib.DrawLine3D(engineTrail[idx1], engineTrail[idx2], tc);
                    }

                    // Particles
                    for (int i = 0; i < maxParticles; i++)
                    {
                        if (particles[i].Active)
                        {
                            float life = particles[i].Lifetime / particles[i].MaxLifetime;
                            float sz   = 0.4f * life;
                            Color pc   = new Color(particles[i].MainColor.R, particles[i].MainColor.G, particles[i].MainColor.B, (int)(255 * life));
                            Raylib.DrawCube(particles[i].Position, sz, sz, sz, pc);
                        }
                    }

                    // Lasers
                    for (int i = 0; i < maxLasers; i++)
                    {
                        if (lasers[i].Active)
                        {
                            Color laserCol = killStreak >= 8 ? Color.Yellow : Color.Green;
                            Color glowCol  = killStreak >= 8 ? new Color(255, 255, 0, 60) : new Color(0, 255, 0, 60);
                            Raylib.DrawCube(lasers[i].Position,      0.15f, 0.15f, 3.0f, laserCol);
                            Raylib.DrawCubeWires(lasers[i].Position, 0.35f, 0.35f, 3.2f, glowCol);
                            Raylib.DrawLine3D(lasers[i].PrevPosition, lasers[i].Position, glowCol);
                        }
                    }

                    // Planet
                    if (planetActive || currentState == GameState.PlanetApproach || currentState == GameState.Landing)
                    {
                        Raylib.DrawSphere(planetPosition, currentPlanetSize, Color.DarkPurple);
                        Raylib.DrawSphereWires(planetPosition, currentPlanetSize + 2.0f, 16, 16, Color.Magenta);

                        if (currentState == GameState.PlanetApproach)
                        {
                            float pulse = 1.0f + MathF.Sin(totalElapsedGameTime * 6.0f) * 0.06f;
                            Raylib.DrawSphereWires(planetPosition, (currentPlanetSize + 8.0f)  * pulse, 12, 12, new Color(255, 0, 255, 80));
                            Raylib.DrawSphereWires(planetPosition, (currentPlanetSize + 15.0f) * pulse, 8,  8,  new Color(180, 0, 255, 40));
                        }
                    }

                    // Obstacles
                    for (int i = 0; i < maxObstacles; i++)
                    {
                        float closeness = 1.0f - Math.Clamp(Vector3.Distance(shipPosition, obstacles[i].Position) / 60.0f, 0f, 1f);
                        Color wc = new Color(
                            (int)(obstacles[i].WireColor.R * (1f + closeness * 0.5f)),
                            Math.Min(obstacles[i].WireColor.G + (int)(closeness * 80), 255),
                            Math.Min(obstacles[i].WireColor.B + (int)(closeness * 80), 255),
                            255);
                        Raylib.DrawSphere(obstacles[i].Position,      obstacles[i].Radius, obstacles[i].MainColor);
                        Raylib.DrawSphereWires(obstacles[i].Position, obstacles[i].Radius, 6, 6, wc);
                    }

                    // Ship
                    if (currentState != GameState.GameOver)
                    {
                        float   enginePulse = 1.0f + MathF.Sin(totalElapsedGameTime * 45.0f) * 0.15f;
                        Vector3 exhaustPos  = shipPosition + new Vector3(0, 0, 1.4f + (shipLengthModifier / 2));

                        if (isBoosting)
                        {
                            Raylib.DrawCube(exhaustPos,      0.7f * enginePulse, 0.7f * enginePulse, 4.5f, Color.SkyBlue);
                            Raylib.DrawCubeWires(exhaustPos, 0.75f * enginePulse, 0.75f * enginePulse, 4.6f, Color.Blue);
                        }
                        else
                        {
                            Raylib.DrawCube(exhaustPos, 0.5f * enginePulse, 0.5f * enginePulse, 1.0f, Color.Orange);
                        }

                        Rlgl.PushMatrix();
                        Rlgl.Translatef(shipPosition.X, shipPosition.Y, shipPosition.Z);
                        Rlgl.Rotatef(shipRoll,  0, 0, 1);
                        Rlgl.Rotatef(shipPitch, 1, 0, 0);

                        Vector3 bodySize = new Vector3(1.2f, 0.6f, 2.8f + shipLengthModifier);
                        Vector3 wingSize = new Vector3(4.5f, 0.15f, 0.8f + shipLengthModifier * 0.2f);

                        Color hullCol = hitFlashTimer > 0 ? new Color(200, 30, 30, 255) : Color.DarkBlue;

                        Raylib.DrawCube(Vector3.Zero,      bodySize.X, bodySize.Y, bodySize.Z, hullCol);
                        Raylib.DrawCubeWires(Vector3.Zero, bodySize.X, bodySize.Y, bodySize.Z, Color.SkyBlue);
                        Raylib.DrawCube(Vector3.Zero,      wingSize.X, wingSize.Y, wingSize.Z, Color.Blue);
                        Raylib.DrawCubeWires(Vector3.Zero, wingSize.X, wingSize.Y, wingSize.Z, Color.DarkBlue);

                        if (hasRamp)
                        {
                            Vector3 rampPos = new Vector3(0, -0.4f, -1.5f - shipLengthModifier / 2);
                            Raylib.DrawCube(rampPos,      1.0f, 0.2f, 1.5f, Color.DarkGray);
                            Raylib.DrawCubeWires(rampPos, 1.0f, 0.2f, 1.5f, Color.Gray);
                        }

                        Rlgl.PopMatrix();
                    }

                    Raylib.EndMode3D();

                    // --- HUD ---
                    if (currentState == GameState.Flying)
                    {
                        Raylib.DrawRectangleGradientH(0, 0, screenWidth / 2, 60, new Color(0, 50, 100, 110), new Color(0, 0, 0, 0));
                        Raylib.DrawFPS(20, 15);
                        Raylib.DrawText($"SCORE: {score:D7}", 110, 15, 24, Color.Green);
                        Raylib.DrawLine(0, 50, screenWidth, 50, Color.DarkGreen);

                        Raylib.DrawText($"BEST: {highScore:D7}", screenWidth - 230, 15, 20, new Color(100, 200, 100, 180));

                        string diffText = difficultyScale >= 3.0f ? "INSANE" : difficultyScale >= 2.0f ? "HARD" : difficultyScale >= 1.5f ? "MEDIUM" : "NORMAL";
                        Color  diffCol  = difficultyScale >= 3.0f ? Color.Red : difficultyScale >= 2.0f ? Color.Orange : difficultyScale >= 1.5f ? Color.Yellow : Color.Green;
                        Raylib.DrawText($"DIFF: {diffText}", screenWidth - 230, 38, 16, diffCol);

                        Color armorColor = shipArmor > 60 ? Color.Green : shipArmor > 30 ? Color.Yellow : Color.Red;
                        Raylib.DrawText("HULL:", 20, 60, 20, Color.LightGray);
                        Raylib.DrawRectangle(80, 64, 120, 12, Color.DarkGray);
                        Raylib.DrawRectangle(80, 64, (int)(120 * (shipArmor / 100f)), 12, armorColor);
                        Raylib.DrawRectangleLines(80, 64, 120, 12, Color.Gray);

                        float nitroRatio = currentNitro / maxNitro;
                        Raylib.DrawText("NITRO:", 220, 60, 20, Color.LightGray);
                        Raylib.DrawRectangle(300, 64, 140, 12, Color.DarkGray);
                        Raylib.DrawRectangle(300, 64, (int)(140 * nitroRatio), 12, isBoosting ? Color.SkyBlue : new Color(0, 80, 200, 255));
                        Raylib.DrawRectangleLines(300, 64, 140, 12, Color.Gray);

                        if (!isBoosting && currentNitro < maxNitro)
                        {
                            float pulse = MathF.Sin(totalElapsedGameTime * 4f) * 0.5f + 0.5f;
                            Raylib.DrawRectangle(300, 64, (int)(140 * nitroRatio), 12, new Color(0, (int)(80 + pulse * 80), 200, 180));
                        }

                        if (killStreak >= 2)
                        {
                            Color streakCol = killStreak >= 8 ? Color.Yellow : killStreak >= 4 ? Color.Orange : Color.White;
                            Raylib.DrawText($"x{killStreak} STREAK!", screenWidth / 2 - 60, 60, 22, streakCol);
                        }

                        int m = 1 + (killStreak / 4) + (isBoosting ? 1 : 0);
                        if (m > 1)
                            Raylib.DrawText($"x{m} MULTIPLIER", screenWidth / 2 - 70, 85, 18, Color.Gold);

                        // Cutscene overlays
                        if (currentState == GameState.PlanetApproach)
                        {
                            float t = cutsceneTimer / CUTSCENE_DURATION;
                            if (t > 0.3f && t < 0.38f)
                            {
                                float flashT = 1.0f - (t - 0.3f) / 0.08f;
                                Raylib.DrawRectangle(0, 0, screenWidth, screenHeight, new Color(200, 100, 255, (int)(flashT * 200)));
                            }
                            if (t > 0.32f && t < 0.85f)
                            {
                                float ta = t < 0.42f ? (t - 0.32f) / 0.1f : t > 0.75f ? 1.0f - (t - 0.75f) / 0.1f : 1.0f;
                                int   a  = (int)(ta * 255);
                                Raylib.DrawText("WARNING",                    screenWidth / 2 - 175, screenHeight / 2 - 80, 70, new Color(200, 0, 255, a));
                                Raylib.DrawText("PLANETARY GRAVITY WELL",     screenWidth / 2 - 240, screenHeight / 2 + 10, 28, new Color(255, 100, 255, a));
                                Raylib.DrawText("BRACE FOR ORBITAL INSERTION", screenWidth / 2 - 210, screenHeight / 2 + 50, 22, new Color(200, 200, 255, a));
                            }
                            for (int y = 0; y < screenHeight; y += 4)
                                Raylib.DrawRectangle(0, y, screenWidth, 1, new Color(0, 0, 0, 25));
                            if (t > 0.88f)
                                Raylib.DrawRectangle(0, 0, screenWidth, screenHeight, new Color(0, 0, 0, (int)((t - 0.88f) / 0.12f * 255)));
                            Raylib.DrawRectangle(0, screenHeight - 3, (int)(screenWidth * t), 3, new Color(180, 0, 255, 180));
                        }
                    }
                }

                // --- UPGRADE SCREEN ---
                if (currentState == GameState.Upgrading)
                {
                    Raylib.DrawRectangle(0, 0, screenWidth, screenHeight, new Color(15, 15, 30, 255));
                    Raylib.DrawText("--- PLANETARY OUTPOST OUTFITTERS ---",     screenWidth / 2 - 280, 80,  30, Color.Gold);
                    Raylib.DrawText($"TOKENS AVAILABLE: {upgradeTokens}",        screenWidth / 2 - 120, 150, 22, Color.White);
                    Raylib.DrawText($"SCORE: {score:D7}  |  BEST: {highScore:D7}", screenWidth / 2 - 180, 178, 18, Color.Gray);

                    Raylib.DrawText("[A] INJECT NANO-REPAIR (+50% Hull)",           screenWidth / 2 - 180, 240, 20, upgradeTokens > 0 ? Color.Green : Color.DarkGray);
                    Raylib.DrawText("[L] LENGTHEN CHASSIS STABILITY",               screenWidth / 2 - 180, 290, 20, upgradeTokens > 0 ? Color.Green : Color.DarkGray);
                    Raylib.DrawText($"[B] UPGRADE NITRO CORE (LVL {nitroLevel})",   screenWidth / 2 - 180, 340, 20, upgradeTokens > 0 ? Color.SkyBlue : Color.DarkGray);
                    Raylib.DrawText(hasRamp ? "[R] DEFLECTOR INSTALLED" : "[R] ADD TITANIUM DEFLECTOR RAMP", screenWidth / 2 - 180, 390, 20, (upgradeTokens > 0 && !hasRamp) ? Color.Green : Color.DarkGray);
                    Raylib.DrawText("PRESS [SPACE] TO LAUNCH SHIP",                 screenWidth / 2 - 150, 520, 20, Color.SkyBlue);
                }
                else if (currentState == GameState.Landing)
                {
                    Raylib.DrawRectangle(0, 0, screenWidth, screenHeight, new Color(0, 0, 0, 160));
                    Raylib.DrawText("SAFE DOCKING AREA CLEAR",     screenWidth / 2 - 240, screenHeight / 2 - 30, 36, Color.Magenta);
                    Raylib.DrawText("PRESS 'ENTER' TO TOUCH DOWN", screenWidth / 2 - 150, screenHeight / 2 + 30, 20, Color.White);
                }
                else if (currentState == GameState.GameOver)
                {
                    Raylib.DrawRectangle(0, 0, screenWidth, screenHeight, new Color(40, 0, 0, 220));
                    Raylib.DrawText("CRITICAL FAILURE — SHIP DESTROYED", screenWidth / 2 - 340, screenHeight / 2 - 60, 36, Color.Red);
                    Raylib.DrawText($"FINAL SCORE: {score:D7}",          screenWidth / 2 - 150, screenHeight / 2,      28, Color.White);
                    Raylib.DrawText($"HIGH SCORE:  {highScore:D7}",      screenWidth / 2 - 150, screenHeight / 2 + 36, 28, score >= highScore ? Color.Gold : Color.Gray);
                    Raylib.DrawText("PRESS 'R' TO RESPAWN CHASSIS",      screenWidth / 2 - 150, screenHeight / 2 + 80, 20, Color.Gray);
                }

                // Controls hint
                if (controlsTimer > 0 && currentState == GameState.Flying)
                {
                    float alpha = controlsTimer < 1.5f ? (controlsTimer / 1.5f) : 1.0f;
                    int   a     = (int)(alpha * 200);
                    Raylib.DrawRectangle(screenWidth / 2 - 220, screenHeight - 90, 440, 70, new Color(0, 0, 0, a / 2));
                    Raylib.DrawText("WASD: Move   SPACE: Fire   SHIFT: Nitro Boost", screenWidth / 2 - 210, screenHeight - 78, 18, new Color(200, 200, 200, a));
                    Raylib.DrawText("Shoot asteroids to build kill streak & score multiplier", screenWidth / 2 - 210, screenHeight - 54, 16, new Color(150, 150, 200, a));
                }

                Raylib.EndTextureMode();

                // --- PASS 2: SHADER TO SCREEN ---
                Raylib.BeginDrawing();
                Raylib.ClearBackground(Color.Black);
                Raylib.BeginShaderMode(screenShader);
                Raylib.DrawTextureRec(
                    targetCanvas.Texture,
                    new Rectangle(0, 0, targetCanvas.Texture.Width, -targetCanvas.Texture.Height),
                    Vector2.Zero,
                    Color.White
                );
                Raylib.EndShaderMode();
                Raylib.EndDrawing();
            }

            // --- CLEANUP ---
            Raylib.UnloadShader(screenShader);
            Raylib.UnloadRenderTexture(targetCanvas);
            Raylib.UnloadSound(rumbleSound);  Raylib.UnloadSound(stingSound);
            Raylib.UnloadSound(droneSound);   Raylib.UnloadSound(laserSound);
            Raylib.UnloadSound(laserHighSound); Raylib.UnloadSound(explodeSound);
            Raylib.UnloadSound(hullHitSound); Raylib.UnloadSound(nitroSound);
            Raylib.CloseAudioDevice();
            Raylib.CloseWindow();
		//senseless comment
        }
    }
}
