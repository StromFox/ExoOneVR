using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace ExoOneVR
{
    internal sealed class JupiterParticleMeshes : IDisposable
    {
        private readonly Mesh quad;
        private readonly int layer = LayerMask.NameToLayer("Wormhole");
        private readonly Dictionary<ParticleSystemRenderer, RendererState> renderers = new Dictionary<ParticleSystemRenderer, RendererState>();
        private readonly Dictionary<Material, Material> materials = new Dictionary<Material, Material>();
        private readonly Dictionary<ParticleSystemRenderer, JupiterWeatherMesh> weather = new Dictionary<ParticleSystemRenderer, JupiterWeatherMesh>();
        private JupiterStreakMesh streaks;
        private static readonly List<ParticleSystemVertexStream> AnimatedInstanceStreams = new List<ParticleSystemVertexStream>
        {
            ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Normal, ParticleSystemVertexStream.Color,
            ParticleSystemVertexStream.UV, ParticleSystemVertexStream.AnimFrame
        };

        public JupiterParticleMeshes()
        {
            quad = new Mesh { name = "Jupiter particle quad" };
            quad.vertices = new[]
            {
                new Vector3(-.5f, -.5f, 0f), new Vector3(-.5f, .5f, 0f),
                new Vector3(.5f, .5f, 0f), new Vector3(.5f, -.5f, 0f)
            };
            quad.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            quad.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
            quad.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            quad.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        }

        public void Apply(ParticleSystem[] systems, Scene scene)
        {
            foreach (var system in systems)
            {
                if (!system || system.gameObject.scene != scene) continue;
                if (system.name == "WindForcingParticlesGGiant" || system.name == "LightningUnityStyle")
                {
                    var source = system.GetComponent<ParticleSystemRenderer>();
                    if (source && !weather.ContainsKey(source))
                        weather.Add(source, new JupiterWeatherMesh(system, source));
                    continue;
                }
                if (system.name == "StreakAirParticles")
                {
                    if (streaks == null) streaks = new JupiterStreakMesh(system);
                    continue;
                }
                bool booster = system.name == "PodBoosterRocket";
                if (system.gameObject.layer != layer && !booster && system.name != "EscapePods" && system.name != "FireFlyFollowers")
                    continue;
                var renderer = system.GetComponent<ParticleSystemRenderer>();
                if (!renderer || renderer.renderMode != ParticleSystemRenderMode.Billboard || renderers.ContainsKey(renderer))
                    continue;
                var material = renderer.sharedMaterial;
                if (!material || !material.shader || material.shader.name != "Particles/Standard Unlit") continue;

                Material instanced;
                if (!materials.TryGetValue(material, out instanced))
                {
                    instanced = new Material(material) { enableInstancing = true };
                    materials.Add(material, instanced);
                }
                List<ParticleSystemVertexStream> originalStreams = null;
                if (booster)
                {
                    originalStreams = new List<ParticleSystemVertexStream>();
                    renderer.GetActiveVertexStreams(originalStreams);
                    instanced.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                }
                renderers.Add(renderer, new RendererState(material, renderer.mesh, renderer.enableGPUInstancing, originalStreams));
                // Keep the running particle systems and stock shader. Submit one shared quad through Unity's instancing path.
                renderer.renderMode = ParticleSystemRenderMode.Mesh;
                renderer.mesh = quad;
                renderer.sharedMaterial = instanced;
                renderer.enableGPUInstancing = true;
                if (booster)
                    // The original billboard's UV2/AnimBlend layout cannot feed the GPU instance shader.
                    renderer.SetActiveVertexStreams(AnimatedInstanceStreams);
            }
        }

        public void Dispose()
        {
            if (streaks != null) streaks.Dispose();
            foreach (var mesh in weather.Values) mesh.Dispose();
            foreach (var saved in renderers)
            {
                var renderer = saved.Key;
                if (!renderer || renderer.mesh != quad) continue;
                renderer.mesh = saved.Value.Mesh;
                renderer.sharedMaterial = saved.Value.Material;
                renderer.enableGPUInstancing = saved.Value.Instancing;
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
                if (saved.Value.Streams != null) renderer.SetActiveVertexStreams(saved.Value.Streams);
            }
            foreach (var material in materials.Values)
                UnityEngine.Object.Destroy(material);
            UnityEngine.Object.Destroy(quad);
        }

        private struct RendererState
        {
            public readonly Material Material;
            public readonly Mesh Mesh;
            public readonly bool Instancing;
            public readonly List<ParticleSystemVertexStream> Streams;

            public RendererState(Material material, Mesh mesh, bool instancing, List<ParticleSystemVertexStream> streams)
            {
                Material = material;
                Mesh = mesh;
                Instancing = instancing;
                Streams = streams;
            }
        }
    }

    internal sealed class JupiterStreakMesh : IDisposable
    {
        private struct CameraMotion
        {
            public int Frame;
            public Vector3 Position;
            public Vector3 Velocity;
        }

        private struct StreakVertex
        {
            public Vector3 Position;
            public Vector3 Normal;
            public Color32 Color;
            public Vector2 UV;

            public StreakVertex(Vector3 position, Vector3 normal, Color32 color, Vector2 uv)
            {
                Position = position;
                Normal = normal;
                Color = color;
                UV = uv;
            }
        }

        private const MeshUpdateFlags UpdateFlags = MeshUpdateFlags.DontRecalculateBounds |
            MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers;
        private readonly ParticleSystem system;
        private readonly ParticleSystemRenderer source;
        private readonly GameObject proxy;
        private readonly MeshRenderer renderer;
        private readonly Mesh mesh;
        private readonly ParticleSystem.Particle[] particles;
        private readonly StreakVertex[] vertices;
        private readonly Dictionary<Camera, CameraMotion> cameraMotion = new Dictionary<Camera, CameraMotion>();
        private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        private readonly bool renderingWasOff;
        private readonly ParticleSystemRenderMode originalMode;
        private int indexCount;

        public JupiterStreakMesh(ParticleSystem system)
        {
            this.system = system;
            source = system.GetComponent<ParticleSystemRenderer>();
            renderingWasOff = source.forceRenderingOff;
            originalMode = source.renderMode;
            source.forceRenderingOff = true;
            source.renderMode = ParticleSystemRenderMode.None;

            mesh = new Mesh { name = "Jupiter air streak geometry" };
            mesh.MarkDynamic();
            int capacity = system.main.maxParticles;
            particles = new ParticleSystem.Particle[capacity];
            vertices = new StreakVertex[capacity * 4];
            mesh.SetVertexBufferParams(vertices.Length,
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2));
            var indices = new int[capacity * 6];
            for (int i = 0; i < capacity; i++)
            {
                int v = i * 4, t = i * 6;
                indices[t] = v; indices[t + 1] = v + 1; indices[t + 2] = v + 2;
                indices[t + 3] = v; indices[t + 4] = v + 2; indices[t + 5] = v + 3;
            }
            mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt32);
            mesh.SetIndexBufferData(indices, 0, 0, indices.Length, UpdateFlags);
            mesh.subMeshCount = 1;
            proxy = new GameObject("Jupiter air streaks", typeof(MeshFilter), typeof(MeshRenderer));
            proxy.transform.SetParent(source.transform, false);
            proxy.layer = source.gameObject.layer;
            proxy.GetComponent<MeshFilter>().sharedMesh = mesh;
            renderer = proxy.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = source.sharedMaterial;
            renderer.shadowCastingMode = source.shadowCastingMode;
            renderer.receiveShadows = source.receiveShadows;
            renderer.sortingLayerID = source.sortingLayerID;
            renderer.sortingOrder = source.sortingOrder;
            Camera.onPreCull += RebuildForCamera;
        }

        private void RebuildForCamera(Camera camera)
        {
            if (!source || !proxy.activeInHierarchy || (camera.cullingMask & (1 << proxy.layer)) == 0) return;
            renderer.enabled = !renderingWasOff && source.enabled && system.particleCount != 0;
            if (!renderer.enabled) return;

            // Use the stock simulation and material with a fixed-size draw buffer for every eye.
            int count = system.GetParticles(particles);
            var main = system.main;
            var simulation = main.simulationSpace == ParticleSystemSimulationSpace.Custom ? main.customSimulationSpace :
                main.simulationSpace == ParticleSystemSimulationSpace.Local ? source.transform : null;
            var fromSimulation = simulation ? simulation.localToWorldMatrix : Matrix4x4.identity;
            var intoMesh = source.transform.worldToLocalMatrix;
            var scale = main.scalingMode == ParticleSystemScalingMode.Hierarchy ? source.transform.lossyScale :
                main.scalingMode == ParticleSystemScalingMode.Local ? source.transform.localScale : Vector3.one;
            var rotation = camera.transform.rotation;
            var forward = rotation * Vector3.forward;
            var normal = intoMesh.MultiplyVector(-forward).normalized;
            var cameraPosition = camera.transform.position;
            var relativeMotion = CameraVelocity(camera, cameraPosition) * source.cameraVelocityScale;
            var minimum = Vector3.positiveInfinity;
            var maximum = Vector3.negativeInfinity;
            float lengthScale = source.lengthScale;
            float velocityScale = source.velocityScale;
            var pivot = source.pivot;
            for (int i = 0; i < count; i++)
            {
                var particle = particles[i];
                var position = fromSimulation.MultiplyPoint3x4(particle.position);
                var velocity = fromSimulation.MultiplyVector(particle.totalVelocity) - relativeMotion;
                var axis = -velocity.normalized;
                if (axis == Vector3.zero) axis = rotation * Vector3.down;
                var size = particle.GetCurrentSize3D(system);
                var length = Mathf.Abs(size.y * scale.y) * lengthScale + velocityScale * velocity.magnitude;
                var width = Mathf.Abs(size.x * scale.x);
                var face = (position - cameraPosition).normalized;
                var x = intoMesh.MultiplyVector(axis * length);
                var y = intoMesh.MultiplyVector(Vector3.Cross(face, axis).normalized * width);
                var center = intoMesh.MultiplyPoint3x4(position) + x * pivot.x + y * pivot.y;
                Vector3 lowerLeft = center - (x + y) * .5f, upperLeft = center + (y - x) * .5f;
                Vector3 upperRight = center + (x + y) * .5f, lowerRight = center + (x - y) * .5f;
                var color = particle.GetCurrentColor(system);
                int v = i * 4;
                vertices[v] = new StreakVertex(lowerLeft, normal, color, Vector2.zero);
                vertices[v + 1] = new StreakVertex(upperLeft, normal, color, Vector2.up);
                vertices[v + 2] = new StreakVertex(upperRight, normal, color, Vector2.one);
                vertices[v + 3] = new StreakVertex(lowerRight, normal, color, Vector2.right);
                minimum = Vector3.Min(minimum, Vector3.Min(Vector3.Min(lowerLeft, upperLeft), Vector3.Min(upperRight, lowerRight)));
                maximum = Vector3.Max(maximum, Vector3.Max(Vector3.Max(lowerLeft, upperLeft), Vector3.Max(upperRight, lowerRight)));
            }
            mesh.SetVertexBufferData(vertices, 0, 0, count * 4, 0, UpdateFlags);
            if (indexCount != count * 6)
            {
                indexCount = count * 6;
                mesh.SetSubMesh(0, new SubMeshDescriptor(0, indexCount) { vertexCount = count * 4 }, UpdateFlags);
            }
            mesh.bounds = new Bounds((minimum + maximum) * .5f, maximum - minimum);
            source.GetPropertyBlock(properties);
            renderer.SetPropertyBlock(properties);
        }

        private Vector3 CameraVelocity(Camera camera, Vector3 position)
        {
            CameraMotion previous;
            bool known = cameraMotion.TryGetValue(camera, out previous);
            int frame = Time.frameCount;
            if (known && previous.Frame == frame) return previous.Velocity;
            float dt = Time.deltaTime;
            var velocity = known && previous.Frame == frame - 1 && dt > 0f ?
                (position - previous.Position) / dt : Vector3.zero;
            cameraMotion[camera] = new CameraMotion { Frame = frame, Position = position, Velocity = velocity };
            return velocity;
        }

        public void Dispose()
        {
            Camera.onPreCull -= RebuildForCamera;
            if (source)
            {
                source.renderMode = originalMode;
                source.forceRenderingOff = renderingWasOff;
            }
            UnityEngine.Object.Destroy(proxy);
            UnityEngine.Object.Destroy(mesh);
        }
    }
}
