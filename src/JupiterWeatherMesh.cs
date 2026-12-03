using System;
using UnityEngine;

namespace ExoOneVR
{
    internal sealed class JupiterWeatherMesh : IDisposable
    {
        private readonly ParticleSystemRenderer source;
        private readonly ParticleSystem system;
        private readonly bool renderingWasOff;
        private readonly MeshRenderer body;
        private readonly MeshRenderer trails;
        private readonly Mesh bodyMesh;
        private readonly Mesh trailMesh;
        private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();

        public JupiterWeatherMesh(ParticleSystem system, ParticleSystemRenderer source)
        {
            this.system = system;
            this.source = source;
            renderingWasOff = source.forceRenderingOff;
            if (source.renderMode != ParticleSystemRenderMode.None && source.sharedMaterial)
            {
                bodyMesh = new Mesh { name = source.name + " body" };
                body = CreateRenderer(bodyMesh, source.sharedMaterial);
            }
            if (source.trailMaterial)
            {
                trailMesh = new Mesh { name = source.name + " trails" };
                trails = CreateRenderer(trailMesh, source.trailMaterial);
            }
            source.forceRenderingOff = true;
            Camera.onPreCull += RebuildForCamera;
        }

        private MeshRenderer CreateRenderer(Mesh mesh, Material material)
        {
            mesh.MarkDynamic();
            var proxy = new GameObject(mesh.name, typeof(MeshFilter), typeof(MeshRenderer));
            proxy.transform.SetParent(source.transform, false);
            proxy.layer = source.gameObject.layer;
            proxy.GetComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = proxy.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = source.shadowCastingMode;
            renderer.receiveShadows = source.receiveShadows;
            renderer.sortingLayerID = source.sortingLayerID;
            renderer.sortingOrder = source.sortingOrder;
            renderer.enabled = false;
            return renderer;
        }

        private void RebuildForCamera(Camera camera)
        {
            if (!source || !source.gameObject.activeInHierarchy ||
                (camera.cullingMask & (1 << source.gameObject.layer)) == 0) return;
            bool visible = source.enabled && !renderingWasOff;
            bool live = visible && system.particleCount != 0;
            var trailModule = system.trails;
            bool drawTrails = visible && trailModule.enabled && (live || !trailModule.dieWithParticles);
            if (live || drawTrails) source.GetPropertyBlock(properties);
            if (body)
            {
                if (live) source.BakeMesh(bodyMesh, camera, false);
                body.enabled = live && bodyMesh.vertexCount != 0;
                if (body.enabled) body.SetPropertyBlock(properties);
            }
            if (trails)
            {
                if (drawTrails) source.BakeTrailsMesh(trailMesh, camera, false);
                trails.enabled = drawTrails && trailMesh.vertexCount != 0;
                if (trails.enabled) trails.SetPropertyBlock(properties);
            }
        }

        public void Dispose()
        {
            Camera.onPreCull -= RebuildForCamera;
            if (source) source.forceRenderingOff = renderingWasOff;
            if (body) UnityEngine.Object.Destroy(body.gameObject);
            if (trails) UnityEngine.Object.Destroy(trails.gameObject);
            if (bodyMesh) UnityEngine.Object.Destroy(bodyMesh);
            if (trailMesh) UnityEngine.Object.Destroy(trailMesh);
        }
    }
}
