// <copyright file="ColorPickerToolSystem.cs" company="Yenyang's Mods. MIT License">
// Copyright (c) Yenyang's Mods. MIT License. All rights reserved.
// </copyright>

namespace Recolor.Systems.Tools
{
    using System;
    using Colossal.Entities;
    using Colossal.Logging;
    using Game.Common;
    using Game.Input;
    using Game.Objects;
    using Game.Prefabs;
    using Game.Rendering;
    using Game.Tools;
    using Recolor;
    using Recolor.Domain;
    using Recolor.Domain.Palette;
    using Recolor.Systems.ColorVariations;
    using Recolor.Systems.Palettes;
    using Recolor.Systems.SelectedInfoPanel;
    using Unity.Collections;
    using Unity.Entities;
    using Unity.Jobs;
    using static Recolor.Systems.SelectedInfoPanel.SIPColorFieldsSystem;

    /// <summary>
    /// A tool for picking colors from meshes.
    /// </summary>
    public partial class ColorPickerToolSystem : ToolBaseSystem
    {
        private ILog m_Log;
        private Entity m_PreviousRaycastedEntity;
        private Entity m_PreviousSelectedEntity;
        private EntityQuery m_HighlightedQuery;
        private SIPColorFieldsSystem m_SelectedInfoPanelColorFieldsSystem;
        private ToolOutputBarrier m_Barrier;
        private GenericTooltipSystem m_GenericTooltipSystem;
        private CustomColorVariationSystem m_CustomColorVariationSystem;
        private PaletteInstanceManagerSystem m_PaletteInstanceManagerSystem;
        private AssignedPaletteCustomColorSystem m_AssignedPaletteCustomColorSystem;

        /// <inheritdoc/>
        public override string toolID => "ColorPickerTool";

        /// <inheritdoc/>
        public override PrefabBase GetPrefab()
        {
            return null;
        }

        /// <inheritdoc/>
        public override bool TrySetPrefab(PrefabBase prefab)
        {
            return false;
        }

        /// <inheritdoc/>
        public override void InitializeRaycast()
        {
            base.InitializeRaycast();
            m_ToolRaycastSystem.collisionMask = CollisionMask.OnGround | CollisionMask.Overground;
            m_ToolRaycastSystem.typeMask = TypeMask.MovingObjects | TypeMask.StaticObjects | TypeMask.Lanes;
            m_ToolRaycastSystem.raycastFlags |= RaycastFlags.SubBuildings | RaycastFlags.SubElements;
            m_ToolRaycastSystem.netLayerMask = Game.Net.Layer.Fence;
            m_ToolRaycastSystem.utilityTypeMask = Game.Net.UtilityTypes.Fence;
        }

        /// <summary>
        /// For stopping the tool. Probably with esc key.
        /// </summary>
        public void RequestDisable()
        {
            m_ToolSystem.activeTool = m_DefaultToolSystem;
        }

        /// <inheritdoc/>
        protected override void OnCreate()
        {
            base.OnCreate();
            Enabled = false;
            m_Log = Mod.Instance.Log;
            m_Log.Info($"{nameof(ColorPickerToolSystem)}.{nameof(OnCreate)}");
            m_SelectedInfoPanelColorFieldsSystem = World.GetOrCreateSystemManaged<SIPColorFieldsSystem>();
            m_Barrier = World.GetOrCreateSystemManaged<ToolOutputBarrier>();
            m_CustomColorVariationSystem = World.GetOrCreateSystemManaged<CustomColorVariationSystem>();
            m_PaletteInstanceManagerSystem = World.GetOrCreateSystemManaged<PaletteInstanceManagerSystem>();
            m_AssignedPaletteCustomColorSystem = World.GetOrCreateSystemManaged<AssignedPaletteCustomColorSystem>();

            m_HighlightedQuery = SystemAPI.QueryBuilder()
                .WithAll<Highlighted>()
                .WithNone<Deleted, Temp, Overridden>()
                .Build();
            m_GenericTooltipSystem = World.GetOrCreateSystemManaged<GenericTooltipSystem>();
        }

        /// <inheritdoc/>
        protected override void OnStartRunning()
        {
            base.OnStartRunning();
            applyAction.shouldBeEnabled = true;
            m_Log.Debug($"{nameof(ColorPickerToolSystem)}.{nameof(OnStartRunning)}");
            m_GenericTooltipSystem.ClearTooltips();
        }

        /// <inheritdoc/>
        protected override void OnStopRunning()
        {
            base.OnStopRunning();
            EntityManager.AddComponent<BatchesUpdated>(m_HighlightedQuery);
            EntityManager.RemoveComponent<Highlighted>(m_HighlightedQuery);
            m_PreviousRaycastedEntity = Entity.Null;
            m_Log.Debug($"{nameof(ColorPickerToolSystem)}.{nameof(OnStopRunning)}");
            m_GenericTooltipSystem.ClearTooltips();
        }

        /// <inheritdoc/>
        protected override JobHandle OnUpdate(JobHandle inputDeps)
        {
            inputDeps = Dependency;
            EntityCommandBuffer buffer = m_Barrier.CreateCommandBuffer();

            m_GenericTooltipSystem.RegisterIconTooltip("ColorPickerToolIcon", "coui://uil/Standard/PickerPipette.svg");

            if (!GetRaycastResult(out Entity currentRaycastEntity, out RaycastHit _) ||
                !EntityManager.TryGetBuffer(currentRaycastEntity, isReadOnly: true, out DynamicBuffer<MeshColor> meshColorBuffer) ||
                EntityManager.HasComponent<Game.Creatures.Creature>(currentRaycastEntity) ||
                (m_SelectedInfoPanelColorFieldsSystem.ShowPaletteChoices &&
                !EntityManager.HasBuffer<AssignedPalette>(currentRaycastEntity)))
            {
                buffer.AddComponent<BatchesUpdated>(m_HighlightedQuery, EntityQueryCaptureMode.AtPlayback);
                buffer.RemoveComponent<Highlighted>(m_HighlightedQuery, EntityQueryCaptureMode.AtPlayback);
                m_PreviousRaycastedEntity = Entity.Null;
                return inputDeps;
            }

            if (currentRaycastEntity != m_PreviousRaycastedEntity)
            {
                m_PreviousRaycastedEntity = currentRaycastEntity;
                NativeArray<Entity> entities = m_HighlightedQuery.ToEntityArray(Allocator.Temp);
                buffer.AddComponent<BatchesUpdated>(entities);
                buffer.RemoveComponent<Highlighted>(entities);
            }

            if (m_HighlightedQuery.IsEmptyIgnoreFilter)
            {
                buffer.AddComponent<BatchesUpdated>(currentRaycastEntity);
                buffer.AddComponent<Highlighted>(currentRaycastEntity);
                m_PreviousRaycastedEntity = currentRaycastEntity;
            }

            if (!applyAction.WasReleasedThisFrame() || m_ToolSystem.selected == Entity.Null)
            {
                return inputDeps;
            }

            if (!m_SelectedInfoPanelColorFieldsSystem.ShowPaletteChoices)
            {
                if (m_SelectedInfoPanelColorFieldsSystem.SingleInstance && !EntityManager.HasComponent<Plant>(m_ToolSystem.selected))
                {
                    ChangeInstanceColorSet(meshColorBuffer[0].m_ColorSet, ref buffer, m_ToolSystem.selected);
                }
                else if ((!m_SelectedInfoPanelColorFieldsSystem.SingleInstance || EntityManager.HasComponent<Plant>(m_ToolSystem.selected)) && m_SelectedInfoPanelColorFieldsSystem.TryGetAssetSeasonIdentifier(m_ToolSystem.selected, out AssetSeasonIdentifier assetSeasonIdentifier, out ColorSet _))
                {
                    ChangeColorVariation(meshColorBuffer[0].m_ColorSet, ref buffer, m_ToolSystem.selected, assetSeasonIdentifier);
                    GenerateOrUpdateCustomColorVariationEntity(ref buffer, m_ToolSystem.selected, assetSeasonIdentifier);
                }
            }
            else if (EntityManager.TryGetBuffer(currentRaycastEntity, isReadOnly: true, out DynamicBuffer<AssignedPalette> assignedPalettes))
            {
                ColorSet colorSet = meshColorBuffer[0].m_ColorSet;
                for (int i = 0; i < assignedPalettes.Length; i++)
                {
                    if (EntityManager.TryGetComponent(assignedPalettes[i].m_PaletteInstanceEntity, out PrefabRef palettePrefabEntity))
                    {
                        AssignPalette(assignedPalettes[i].m_Channel, m_ToolSystem.selected, palettePrefabEntity, ref colorSet);
                    }
                }

                if (colorSet.m_Channel0 != meshColorBuffer[0].m_ColorSet[0] ||
                    colorSet.m_Channel1 != meshColorBuffer[0].m_ColorSet[1] ||
                    colorSet.m_Channel2 != meshColorBuffer[0].m_ColorSet[2])
                {
                    ChangeInstanceColorSet(colorSet, ref buffer, m_ToolSystem.selected);
                }
            }

            m_ToolSystem.activeTool = m_DefaultToolSystem;
            return inputDeps;
        }

        private void ChangeInstanceColorSet(ColorSet colorSet, ref EntityCommandBuffer buffer, Entity entity)
        {
            if (m_SelectedInfoPanelColorFieldsSystem.SingleInstance &&
               !EntityManager.HasComponent<Plant>(entity) &&
                EntityManager.TryGetBuffer(entity, isReadOnly: true, out DynamicBuffer<MeshColor> meshColorBuffer) &&
                meshColorBuffer.Length > 0 &&
                EntityManager.TryGetComponent<Game.Prefabs.PrefabRef>(entity, out PrefabRef prefabRef) &&
                EntityManager.TryGetBuffer<Game.Prefabs.SubMesh>(prefabRef.m_Prefab, isReadOnly: true, out DynamicBuffer<Game.Prefabs.SubMesh> submeshes) &&
                submeshes.Length > 0)
            {
                if (!EntityManager.TryGetBuffer(entity, isReadOnly: false, out DynamicBuffer<Game.Rendering.CustomMeshColor> customMeshColors) ||
                    customMeshColors.Length != meshColorBuffer.Length)
                {
                    if (!EntityManager.HasBuffer<Game.Rendering.CustomMeshColor>(entity))
                    {
                        customMeshColors = EntityManager.AddBuffer<Game.Rendering.CustomMeshColor>(entity);

                        // Adding a buffer moves the entity to another chunk, so the previous handle is no longer valid.
                        meshColorBuffer = EntityManager.GetBuffer<MeshColor>(entity, isReadOnly: true);
                    }

                    for (int i = 0; i < submeshes.Length; i++)
                    {
                        if (meshColorBuffer.Length > i)
                        {
                            customMeshColors.Add(new Game.Rendering.CustomMeshColor() { m_ColorSet = meshColorBuffer[i].m_ColorSet });
                        }
                        else
                        {
                            customMeshColors.Add(new Game.Rendering.CustomMeshColor() { m_ColorSet = meshColorBuffer[0].m_ColorSet });
                        }
                    }
                }

                if (!EntityManager.TryGetBuffer(entity, isReadOnly: false, out DynamicBuffer<Game.Rendering.CustomMeshColor> customMeshColorBuffer))
                {
                    return;
                }

                for (int i = 0; i < submeshes.Length; i++)
                {
                    Game.Rendering.CustomMeshColor customMeshColor = customMeshColorBuffer[i];
                    customMeshColor.m_ColorSet = colorSet;
                    customMeshColorBuffer[i] = customMeshColor;
                }

                if (submeshes.Length > 1)
                {
                    DynamicBuffer<Domain.CustomMeshColor> recolorCustomMeshColors = buffer.AddBuffer<Domain.CustomMeshColor>(entity);
                    for (int i = 0; i < submeshes.Length; i++)
                    {
                        recolorCustomMeshColors.Add(new Domain.CustomMeshColor(colorSet));
                    }
                }

                buffer.AddComponent<BatchesUpdated>(entity);
                buffer.SetComponentEnabled<Game.Rendering.CustomMeshColor>(entity, true);
                m_SelectedInfoPanelColorFieldsSystem.CurrentState = State.ColorChangeScheduled | State.UpdateButtonStates;
            }
        }

        private void ChangeColorVariation(ColorSet colorSet, ref EntityCommandBuffer buffer, Entity entity, AssetSeasonIdentifier assetSeasonIdentifier)
        {
            if (!EntityManager.HasBuffer<Game.Rendering.CustomMeshColor>(entity) ||
                !EntityManager.IsComponentEnabled<Game.Rendering.CustomMeshColor>(entity) ||
               (EntityManager.TryGetBuffer(entity, isReadOnly: true, out DynamicBuffer<Game.Rendering.CustomMeshColor> customMeshColors) &&
                customMeshColors.Length == 0))
            {
                if (!EntityManager.TryGetComponent(entity, out PrefabRef prefabRef) || !EntityManager.TryGetBuffer(prefabRef.m_Prefab, isReadOnly: true, out DynamicBuffer<SubMesh> subMeshBuffer))
                {
                    return;
                }

                int length = subMeshBuffer.Length;
                if (EntityManager.HasComponent<Tree>(entity))
                {
                    length = Math.Min(4, subMeshBuffer.Length);
                }

                for (int i = 0; i < length; i++)
                {
                    if (!EntityManager.TryGetBuffer(subMeshBuffer[i].m_SubMesh, isReadOnly: false, out DynamicBuffer<ColorVariation> colorVariationBuffer) || colorVariationBuffer.Length < assetSeasonIdentifier.m_Index)
                    {
                        continue;
                    }

                    ColorVariation colorVariation = colorVariationBuffer[assetSeasonIdentifier.m_Index];
                    colorVariation.m_ColorSet = colorSet;
                    colorVariationBuffer[assetSeasonIdentifier.m_Index] = colorVariation;
                    buffer.AddComponent<BatchesUpdated>(entity);
                }

                m_SelectedInfoPanelColorFieldsSystem.CurrentState = State.ColorChangeScheduled;
            }
        }


        private void GenerateOrUpdateCustomColorVariationEntity(ref EntityCommandBuffer buffer, Entity entity, AssetSeasonIdentifier assetSeasonIdentifier)
        {
            if (!EntityManager.TryGetComponent(entity, out PrefabRef prefabRef) || !EntityManager.TryGetBuffer(prefabRef.m_Prefab, isReadOnly: true, out DynamicBuffer<SubMesh> subMeshBuffer))
            {
                return;
            }

            if (!EntityManager.TryGetBuffer(subMeshBuffer[0].m_SubMesh, isReadOnly: true, out DynamicBuffer<ColorVariation> colorVariationBuffer) || colorVariationBuffer.Length < assetSeasonIdentifier.m_Index)
            {
                return;
            }

            ColorSet colorSet = colorVariationBuffer[assetSeasonIdentifier.m_Index].m_ColorSet;
            if (!EntityManager.HasComponent<Tree>(entity))
            {
                m_CustomColorVariationSystem.CreateOrUpdateCustomColorVariationEntity(buffer, subMeshBuffer[0].m_SubMesh, colorSet, assetSeasonIdentifier.m_Index);
            }
            else
            {
                int length = Math.Min(4, subMeshBuffer.Length);
                for (int i = 0; i < length; i++)
                {
                    if (!m_PrefabSystem.TryGetPrefab(subMeshBuffer[i].m_SubMesh, out PrefabBase _))
                    {
                        continue;
                    }

                    m_CustomColorVariationSystem.CreateOrUpdateCustomColorVariationEntity(buffer, subMeshBuffer[i].m_SubMesh, colorSet, assetSeasonIdentifier.m_Index);
                }
            }

            EntityQuery prefabRefQuery = SystemAPI.QueryBuilder()
                .WithAll<PrefabRef>()
                .WithNone<Deleted, Overridden, Temp>()
                .Build();

            NativeArray<Entity> entities = prefabRefQuery.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                if (EntityManager.TryGetComponent(e, out PrefabRef currentPrefabRef) && EntityManager.TryGetBuffer(currentPrefabRef.m_Prefab, isReadOnly: true, out DynamicBuffer<SubMesh> currentSubMeshBuffer) && currentSubMeshBuffer[0].m_SubMesh == subMeshBuffer[0].m_SubMesh)
                {
                    buffer.AddComponent<BatchesUpdated>(e);
                }
            }
        }

        private void AssignPalette(int channel, Entity instanceEntity, Entity prefabEntity, ref ColorSet colorSet)
        {
            if (channel < 0 || channel > 2)
            {
                return;
            }

            if (!EntityManager.HasBuffer<AssignedPalette>(instanceEntity))
            {
                EntityManager.AddBuffer<AssignedPalette>(instanceEntity);
            }

            if (!m_PaletteInstanceManagerSystem.TryGetOrCreatePaletteInstanceEntity(prefabEntity, out Entity paletteInstanceEntity))
            {
                m_Log.Warn($"{nameof(ColorPickerToolSystem)}.{nameof(AssignedPalette)} Could not get or create palette instance entity.");
                return;
            }

            if (!EntityManager.TryGetBuffer(instanceEntity, isReadOnly: true, out DynamicBuffer<MeshColor> meshColorBuffer))
            {
                m_Log.Warn($"{nameof(ColorPickerToolSystem)}.{nameof(AssignedPalette)} Could not get mesh color buffer.");
                return;
            }

            DynamicBuffer<AssignedPalette> paletteAssignments = EntityManager.GetBuffer<AssignedPalette>(instanceEntity, isReadOnly: false);
            for (int i = 0; i < paletteAssignments.Length; i++)
            {
                if (paletteAssignments[i].m_Channel == channel)
                {
                    AssignedPalette paletteAssignment = paletteAssignments[i];
                    paletteAssignment.m_PaletteInstanceEntity = paletteInstanceEntity;
                    paletteAssignments[i] = paletteAssignment;
                    EntityCommandBuffer buffer = m_Barrier.CreateCommandBuffer();
                    if (m_AssignedPaletteCustomColorSystem.TryGetColorFromPalette(instanceEntity, channel, out UnityEngine.Color newColor))
                    {
                        colorSet[channel] = newColor;
                    }

                    m_SelectedInfoPanelColorFieldsSystem.SetPalettePrefabEntity(channel, prefabEntity);

                    return;
                }
            }

            AssignedPalette newPaletteAssignment = new AssignedPalette()
            {
                m_Channel = channel,
                m_PaletteInstanceEntity = paletteInstanceEntity,
            };

            paletteAssignments.Add(newPaletteAssignment);
            if (m_AssignedPaletteCustomColorSystem.TryGetColorFromPalette(instanceEntity, channel, out UnityEngine.Color color))
            {
                colorSet[channel] = color;
            }

            m_SelectedInfoPanelColorFieldsSystem.SetPalettePrefabEntity(channel, prefabEntity);
        }

    }
}
