using Epic.OnlineServices;
using HarmonyLib;
using OWML.Common;
using OWML.Logging;
using OWML.ModHelper;
using OWML.Utils;
using Steamworks;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using TimberHearthForest.API;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using static UnityEngine.ParticleSystem;

namespace TimberHearthForest
{
    public class TimberHearthForest : ModBehaviour
    {
        public static TimberHearthForest Instance;

        private bool IN_SOLAR_SYSTEM = false;
        private const float MAX_FIREFLY_DISTANCE = 100.0f;
        private const int TREE_SPAWN_BATCH_SIZE = 50;  // ~2800 trees, so takes 2800 / TREE_SPAWN_BATCH_SIZE frames to spawn all trees, grass and fireflies

        private bool settingsLocked = false;
        private bool volumetricCloudSettingsLocked = false;

        private Dictionary<Vector3Int, ForestSectorUtils.ForestSector> forestSectors = new Dictionary<Vector3Int, ForestSectorUtils.ForestSector>();

        private List<GameObject> spawnedTrees = new List<GameObject>();
        private List<GameObject> spawnedGrass = new List<GameObject>();
        private List<ParticleSystem> spawnedFireflies = new List<ParticleSystem>();

        private List<(GameObject, float)> cloudObjects = new List<(GameObject, float)>();

        private List<(GameObject, GameObject)> volumetricCloudObjects = new List<(GameObject, GameObject)>();
        private float cloudShaderTimer = 0.0f;

        private bool dynamicWeatherEnabled = true;
        private float dynamicWeatherSeed = UnityEngine.Random.Range(0f, 1000f);
        private float dynamicCloudCoverageThreshold = 0.8f;
        private float dynamicCloudSize = 1.3f;
        private float dynamicCloudTurbulenceStrength = 50.0f;

        private float rainDensityThreshold = 0.8f;
        private float rainDensityStopThreshold = 0.3f;
        private bool isRaining = false;

        private GameObject THSatelliteObject;

        private Sector timberHearthSector;
        private Sector quantumMoonSector;

        private bool forestSectorOptimisationEnabled = true;

        private bool firefliesEnabledAtNight = true;
        private bool firefliesEnabledAtDay = true;

        private List<string> assetBundles = new List<string>();

        public class PropDetails
        {
            public Vector3 rotation;
            public Vector3 position;
        }

        public void Awake()
        {
            Instance = this;
            // You won't be able to access OWML's mod helper in Awake.
            // So you probably don't want to do anything here.
            // Use Start() instead.
        }

        public void Start()
        {
            // Starting here, you'll have access to OWML's mod helper.
            ModHelper.Console.WriteLine($"{nameof(TimberHearthForest)} is loaded!", MessageType.Success);

            new Harmony("GameDev46.TimberHearthForest").PatchAll(Assembly.GetExecutingAssembly());

            // Example of accessing game code.
            OnCompleteSceneLoad(OWScene.TitleScreen, OWScene.TitleScreen); // We start on title screen
            LoadManager.OnCompleteSceneLoad += OnCompleteSceneLoad;
        }

        public void OnCompleteSceneLoad(OWScene previousScene, OWScene newScene)
        {
            IN_SOLAR_SYSTEM = false;
            if (newScene != OWScene.SolarSystem) return;
            IN_SOLAR_SYSTEM = true;

            //ModHelper.Console.WriteLine("Loaded into solar system!", MessageType.Success);

            // Loaded into Solar System!

            // Load tree data and spawn trees
            //string treeSpawnDataPath = ModHelper.Manifest.ModFolderPath + "Assets/treeSpawnData.json";
            string treeSpawnDataPath = Path.Combine(ModHelper.Manifest.ModFolderPath, "Assets", "treeSpawnData.json");
            LoadAndSpawnProps(treeSpawnDataPath);
        }

        /// Called by OWML, once at the start and upon each config setting change.
        public override void Configure(IModConfig config)
        {
            if (!settingsLocked)
            {
                // Update the tree density
                string treeDensityPreset = config.GetSettingsValue<string>("treeDensity");
                UpdatePropDensity(treeDensityPreset, "tree");

                // Update whether tree colliders are enabled
                bool treeCollidersEnabled = config.GetSettingsValue<string>("treeCollidersEnabled") == "Enabled";
                ToggleTreeHitboxes(treeCollidersEnabled);

                // Update sector based on whether the sector optimisation is enabled
                forestSectorOptimisationEnabled = ModHelper.Config.GetSettingsValue<string>("treeOcclusionOptimisation") == "Enabled";

                // Update the grass density
                string grassDensityPreset = config.GetSettingsValue<string>("grassDensity");
                UpdatePropDensity(grassDensityPreset, "grass");

                // Update when fireflies should be active
                string fireflyEnabledState = config.GetSettingsValue<string>("fireflyEnabled");
                firefliesEnabledAtNight = fireflyEnabledState == "Night" || fireflyEnabledState == "Day and Night";
                firefliesEnabledAtDay = fireflyEnabledState == "Day" || fireflyEnabledState == "Day and Night";

                // Update the firefly emitter density
                string fireflyDensityPreset = config.GetSettingsValue<string>("fireflyDensity");
                UpdatePropDensity(fireflyDensityPreset, "firefly");

                // Update whether the geyser landing pad is enabled
                bool geyserLandingPadEnabled = config.GetSettingsValue<string>("geyserLandingPadEnabled") == "Enabled";
                LandingPadUtils.ToggleLandingPadVisibility(geyserLandingPadEnabled);

                // Update the volume of the bird song
                float birdSongVolume = config.GetSettingsValue<float>("birdSongVolume");
                BirdSongUtils.SetBirdSongVolume(birdSongVolume);
            }

            // Update whether volumetric clouds are enabled
            bool volumetricCloudsEnabled = config.GetSettingsValue<string>("volumetricCloudsEnabled") == "Enabled";
            string volumetricCloudQuality = config.GetSettingsValue<string>("volumetricCloudQuality");
            float volumetricCloudResolution = config.GetSettingsValue<float>("volumetricCloudResolution");
            bool volumetricCloudShadowsEnabled = config.GetSettingsValue<string>("volumetricCloudShadowsEnabled") == "Enabled";
            string volumetricCloudSize = config.GetSettingsValue<string>("volumetricCloudSize");
            string volumetricCloudCoverage = config.GetSettingsValue<string>("volumetricCloudCoverage");
            string volumetricCloudTurbulence = config.GetSettingsValue<string>("volumetricCloudTurbulence");
            string volumetricCloudGodRayStrength = config.GetSettingsValue<string>("godRayStrength");

            bool useLegacyClouds = config.GetSettingsValue<string>("volumetricCloudUseLegacy") == "Enabled";

            dynamicWeatherEnabled = config.GetSettingsValue<string>("dynamicWeather") == "Enabled";

            UpdateVolumetricCloudSettings(
                volumetricCloudsEnabled,
                volumetricCloudQuality,
                volumetricCloudResolution,
                volumetricCloudShadowsEnabled,
                volumetricCloudSize,
                volumetricCloudCoverage,
                volumetricCloudTurbulence,
                volumetricCloudGodRayStrength,
                useLegacyClouds
            );

            // Update whether clouds are enabled
            string cloudDensityPreset = config.GetSettingsValue<string>("cloudDensity");
            if (!settingsLocked) UpdateCloudDensity(cloudDensityPreset, volumetricCloudsEnabled);
        }

        private void LoadAndSpawnProps(string spawnDataFileLoc)
        {
            // If the tree spawn data file doesn't exist then exit
            if (!System.IO.File.Exists(spawnDataFileLoc))
            {
                ModHelper.Console.WriteLine($"Couldn't find {spawnDataFileLoc}", MessageType.Error);
                return;
            }

            // Load the tree spawn data and convert it to a list of PropDetails
            List<PropDetails> spawnData = FileLoadingUtils.LoadAndParseJSON(spawnDataFileLoc);

            ModHelper.Console.WriteLine($"Parsed {spawnData.Count} tree details.", MessageType.Success);

            // If the spawn data is null then exit
            if (spawnData == null)
            {
                ModHelper.Console.WriteLine("Loaded data is null.", MessageType.Error);
                return;
            }

            // Spawn the trees on the surface of Timber Hearth
            StartCoroutine(SpawnTrees(spawnData));

            // Setup clouds around Timber Hearth
            SpawnAndSetupClouds();
        }

        private void SpawnAndSetupClouds()
        {
            // Clear the stored cloud renderers
            cloudObjects = new List<(GameObject, float)>();
            volumetricCloudObjects = new List<(GameObject, GameObject)>();

            cloudShaderTimer = 0.0f;

            dynamicWeatherSeed = UnityEngine.Random.Range(0f, 1000f);

            AstroObject timberHearthAstroObject = Locator.GetAstroObject(AstroObject.Name.TimberHearth);
            GameObject cloudHolder = timberHearthAstroObject?.GetComponentInChildren<Sector>()?.transform.gameObject;

            if (cloudHolder == null)
            {
                ModHelper.Console.WriteLine("Couldn't locate the Timber Hearth Sector", MessageType.Error);
                return;
            }

            CloudUtils.SetModDirectoryPath(ModHelper.Manifest.ModFolderPath);
            CloudUtils.SetModConsole(ModHelper.Console);

            CloudUtils.LoadCloudsAssetBundle();
            CloudUtils.LoadVolumetricCloudsAssetBundle();

            CloudUtils.CreateCloud(cloudHolder, 295.0f, "timberHearthClouds", "timberHearthCloudsNormal", 0.0017f, true, ref cloudObjects);
            CloudUtils.CreateCloud(cloudHolder, 295.0f, "timberHearthClouds", "timberHearthCloudsNormal", 0.0017f, false, ref cloudObjects);

            CloudUtils.CreateCloud(cloudHolder, 295.0f, "timberHearthClouds2", "timberHearthCloudsNormal2", 0.0025f, true, ref cloudObjects);
            CloudUtils.CreateCloud(cloudHolder, 295.0f, "timberHearthClouds2", "timberHearthCloudsNormal2", 0.0025f, false, ref cloudObjects);

            CloudUtils.CreateCloud(cloudHolder, 295.0f, "timberHearthClouds3", "timberHearthCloudsNormal3", 0.0034f, true, ref cloudObjects);
            CloudUtils.CreateCloud(cloudHolder, 295.0f, "timberHearthClouds3", "timberHearthCloudsNormal3", 0.0034f, false, ref cloudObjects);

            CloudUtils.CreateVolumetricCloud(cloudHolder, 285.0f, 370.0f, ref volumetricCloudObjects);

            // Update whether volumetric clouds are enabled
            bool volumetricCloudsEnabled = ModHelper.Config.GetSettingsValue<string>("volumetricCloudsEnabled") == "Enabled";
            string volumetricCloudQuality = ModHelper.Config.GetSettingsValue<string>("volumetricCloudQuality");
            float volumetricCloudResolution = ModHelper.Config.GetSettingsValue<float>("volumetricCloudResolution");
            bool volumetricCloudShadowsEnabled = ModHelper.Config.GetSettingsValue<string>("volumetricCloudShadowsEnabled") == "Enabled";
            string volumetricCloudSize = ModHelper.Config.GetSettingsValue<string>("volumetricCloudSize");
            string volumetricCloudCoverage = ModHelper.Config.GetSettingsValue<string>("volumetricCloudCoverage");
            string volumetricCloudTurbulence = ModHelper.Config.GetSettingsValue<string>("volumetricCloudTurbulence");
            string volumetricCloudGodRayStrength = ModHelper.Config.GetSettingsValue<string>("godRayStrength");

            bool useLegacyClouds = ModHelper.Config.GetSettingsValue<string>("volumetricCloudUseLegacy") == "Enabled";

            dynamicWeatherEnabled = ModHelper.Config.GetSettingsValue<string>("dynamicWeather") == "Enabled";

            UpdateVolumetricCloudSettings(
                volumetricCloudsEnabled,
                volumetricCloudQuality,
                volumetricCloudResolution,
                volumetricCloudShadowsEnabled,
                volumetricCloudSize,
                volumetricCloudCoverage,
                volumetricCloudTurbulence,
                volumetricCloudGodRayStrength,
                useLegacyClouds
            );

            // Apply the initial cloud visibility setting
            string cloudDensityPreset = ModHelper.Config.GetSettingsValue<string>("cloudDensity");
            UpdateCloudDensity(cloudDensityPreset, volumetricCloudsEnabled);
        }

        private void UpdateCloudDensity(string cloudDensityPreset, bool volumetricCloudsEnabled)
        {
            int cloudDensity = 3;

            switch (cloudDensityPreset)
            {
                case "High":    cloudDensity = 3; break;
                case "Medium":  cloudDensity = 2; break;
                case "Low":     cloudDensity = 1; break;
                case "Hidden":  cloudDensity = 0; break;
                default:
                    ModHelper.Console.WriteLine($"Unknown cloud density setting: {cloudDensity}", MessageType.Error);
                    break;
            }

            // Hide the flat clouds if volumetric clouds are enabled
            if (volumetricCloudsEnabled) cloudDensity = 0;

            for (int i = 0; i < cloudObjects.Count; i++)
            {
                cloudObjects[i].Item1?.SetActive(i < cloudDensity * 2);
            }
        }

        private void UpdateVolumetricCloudSettings(bool enabled, string quality, float resolution, bool shadowsEnabled, string size, string coverage, string turbulence, string godRayStrength, bool useLegacyClouds)
        {
            float rayStepSize = 10.0f;
            float sunRayStepSize = 20.0f;

            switch (quality)
            {
                case "Ultra":   rayStepSize = 5.0f; sunRayStepSize = 20.0f; break;
                case "High":    rayStepSize = 7.0f; sunRayStepSize = 25.0f; break;
                case "Medium":  rayStepSize = 10.0f; sunRayStepSize = 30.0f; break;
                case "Low":     rayStepSize = 20.0f; sunRayStepSize = 45.0f; break;
                default:
                    ModHelper.Console.WriteLine($"Unknown volumetric cloud quality setting: {quality}", MessageType.Error);
                    break;
            }

            float sizeMultiplier = 1.3f;

            switch (size)
            {
                case "Large":   sizeMultiplier = 0.8f; break;
                case "Medium":  sizeMultiplier = 1.3f; break;
                case "Small":   sizeMultiplier = 1.8f; break;
                default:
                    ModHelper.Console.WriteLine($"Unknown volumetric cloud size setting: {size}", MessageType.Error);
                    break;
            }

            float coverageThreshold = 0.8f;

            switch (coverage)
            {
                case "Full":    coverageThreshold = 0.5f; break;
                case "High":    coverageThreshold = 0.73f; break;
                case "Medium":  coverageThreshold = 0.8f; break;
                case "Low":     coverageThreshold = 0.9f; break;
                default:
                    ModHelper.Console.WriteLine($"Unknown volumetric cloud coverage setting: {coverage}", MessageType.Error);
                    break;
            }

            float turbulenceStrength = 50.0f;

            switch (turbulence)
            {
                case "Intense": turbulenceStrength = 200.0f; break;
                case "High": turbulenceStrength = 100.0f; break;
                case "Medium": turbulenceStrength = 50.0f; break;
                case "Low": turbulenceStrength = 25.0f; break;
                case "None": turbulenceStrength = 0.0f; break;
                default:
                    ModHelper.Console.WriteLine($"Unknown volumetric cloud turbulence setting: {turbulence}", MessageType.Error);
                    break;
            }

            float airDensity = 0.0f;

            switch (godRayStrength)
            {
                case "Strong": airDensity = 0.005f; break;
                case "High": airDensity = 0.002f; break;
                case "Medium": airDensity = 0.001f; break;
                case "Weak": airDensity = 0.0005f; break;
                case "Very Weak": airDensity = 0.0001f; break;
                case "None": airDensity = 0.0f; break;
                default:
                    ModHelper.Console.WriteLine($"Unknown volumetric cloud god ray strength setting: {godRayStrength}", MessageType.Error);
                    break;
            }

            // Only update the global volumetric cloud settings if the settings are not locked
            if (!volumetricCloudSettingsLocked && !settingsLocked)
            {
                // Update the global volumetric cloud settings
                dynamicCloudCoverageThreshold = coverageThreshold;
                dynamicCloudSize = sizeMultiplier;
                dynamicCloudTurbulenceStrength = turbulenceStrength;
            }

            foreach ((GameObject cloud, GameObject shadowCloud) in volumetricCloudObjects)
            {
                if (!volumetricCloudSettingsLocked && !settingsLocked)
                {
                    cloud?.SetActive(enabled);
                    shadowCloud?.SetActive(enabled);
                }

                CloudCompositeRenderer cloudCompositeRenderer = cloud?.GetComponent<CloudCompositeRenderer>();
                if (cloudCompositeRenderer != null)
                {
                    cloudCompositeRenderer.enabled = !useLegacyClouds;
                    cloudCompositeRenderer.resolutionScale = resolution;
                }

                Material cloudMat = cloud.GetComponent<MeshRenderer>()?.material;
                if (cloudMat != null)
                {
                    cloudMat.SetFloat("_StepSize", rayStepSize);
                    cloudMat.SetFloat("_SunStepSize", sunRayStepSize);

                    if (!volumetricCloudSettingsLocked && !settingsLocked)
                    {
                        cloudMat.SetFloat("_CloudScale", sizeMultiplier);
                        cloudMat.SetFloat("_DensityThreshold", coverageThreshold);

                        cloudMat.SetFloat("_WarpStrength", turbulenceStrength);
                        cloudMat.SetFloat("_AirDensity", airDensity);
                    }
                }   

                if (!volumetricCloudSettingsLocked && !settingsLocked)
                {
                    Material cloudShadowMat = shadowCloud?.GetComponent<MeshRenderer>()?.material;
                    if (cloudShadowMat != null)
                    {
                        cloudShadowMat.SetFloat("_CloudScale", sizeMultiplier);
                        cloudShadowMat.SetFloat("_DensityThreshold", coverageThreshold);

                        cloudShadowMat.SetFloat("_WarpStrength", turbulenceStrength);
                    }

                    CloudShadowInjector shadowInjector = shadowCloud?.GetComponent<CloudShadowInjector>();
                    if (shadowInjector != null)
                    {
                        if (enabled && shadowsEnabled)
                        {
                            shadowInjector.EnabledShadows();
                            shadowInjector.shadowsEnabledOnStart = true;
                        }
                        else
                        {
                            shadowInjector.DisableShadows();
                            shadowInjector.shadowsEnabledOnStart = false;
                        }
                    }
                }
            }
        }

        IEnumerator SpawnTrees(List<PropDetails> treeData)
        {
            // Clear the forest sectors
            forestSectors = new Dictionary<Vector3Int, ForestSectorUtils.ForestSector>();

            // Clear the stored trees, grass tufts and particle systems
            spawnedTrees = new List<GameObject>();
            spawnedGrass = new List<GameObject>();

            spawnedFireflies = new List<ParticleSystem>();

            // Wait for scene to load
            yield return new WaitForSeconds(3f);

            // Locate TimberHearth_Body
            //GameObject timberHearthBody = GameObject.Find("TimberHearth_Body");
            GameObject timberHearthBody = Locator.GetAstroObject(AstroObject.Name.TimberHearth)?.transform.gameObject;

            if (timberHearthBody == null)
            {
                ModHelper.Console.WriteLine("Couldn't locate the TimberHearth_Body gameobject", MessageType.Error);
                yield break;
            }

            ModHelper.Console.WriteLine("Located TimberHearth_Body object successfully", MessageType.Success);

            // Get Timber Hearth's mapping satellite
            THSatelliteObject = GameObject.Find("Satellite_Body");

            // Locate the tree template gameobject
            const string treeTemplatePath = "QuantumMoon_Body/Sector_QuantumMoon/State_TH/Interactables_THState/Crater_Surface/Surface_AlpineTrees_Single/QAlpine_Tree_.25 (1)";
            GameObject treeTemplate = PropFinderUtils.GetGameObjectAtPath(treeTemplatePath, ModHelper.Console);

            if (treeTemplate == null)
            {
                ModHelper.Console.WriteLine("Couldn't locate the tree template gameobject at: " + treeTemplatePath, MessageType.Error);
                yield break;
            }

            // Load the tree template's asset bundle to prevent the clones from being invisible
            foreach (var handle in treeTemplate.GetComponentsInChildren<StreamingMeshHandle>(true))
            {
                if (!string.IsNullOrEmpty(handle.assetBundle)) assetBundles.Add(handle.assetBundle);
            }

            // Locate the grass template gameobject
            const string grassTemplatePath = "TimberHearth_Body/Sector_TH/Sector_Village/Sector_LowerVillage/DetailPatches_LowerVillage/LandingGeyserVillageArea/Foliage_TH_GrassPatch (10)";
            GameObject grassTemplate = PropFinderUtils.GetGameObjectAtPath(grassTemplatePath, ModHelper.Console);

            if (grassTemplate == null)
            {
                ModHelper.Console.WriteLine("Couldn't locate the grass template gameobject at: " + grassTemplatePath, MessageType.Error);
                yield break;
            }

            // Load the grass template's asset bundle to prevent the clones from being invisible
            var grassHandle = grassTemplate.GetComponent<StreamingMeshHandle>();
            if (grassHandle) if (!string.IsNullOrEmpty(grassHandle.assetBundle)) assetBundles.Add(grassHandle.assetBundle);

            // Setup and load bird sound asset bundle
            BirdSongUtils.SetModDirectoryPath(ModHelper.Manifest.ModFolderPath);
            BirdSongUtils.SetModConsole(ModHelper.Console);
            BirdSongUtils.LoadBirdSongAssets();

            // Locate the Timber Hearth and Quantum Moon Sector
            timberHearthSector = Locator.GetAstroObject(AstroObject.Name.TimberHearth).GetComponentInChildren<Sector>();
            quantumMoonSector = Locator.GetAstroObject(AstroObject.Name.QuantumMoon).GetComponentInChildren<Sector>();

            timberHearthSector.OnOccupantEnterSector += OnEnterTimberHearth;
            quantumMoonSector.OnOccupantExitSector += OnLeaveQuantumMoon;

            // Load all the asset bundles to prevent the clones from being invisible
            foreach (string bundle in assetBundles) StreamingManager.LoadStreamingAssets(bundle);

            // Load the tree textures
            StreamingManager.LoadStreamingAssets("quantummoon/textures/props");

            // Used to group sectors clones together for a cleaner hierachy
            GameObject sectorsParent = new GameObject($"TH_Forest_Sectors");
            sectorsParent.transform.SetParent(timberHearthSector.transform, false);
            sectorsParent.transform.localPosition = Vector3.zero;
            sectorsParent.transform.localRotation = Quaternion.identity;

            int index = 0;

            foreach (PropDetails detail in treeData) {
                // Get the detail's sector location
                Vector3 THLocalCoords = new Vector3(detail.position.x, detail.position.y, detail.position.z);
                Vector3Int sectorCoords = ForestSectorUtils.GetSectorCoordsFromTHCoords(THLocalCoords);

                Vector3 detailWorldCoords = timberHearthBody.transform.TransformPoint(THLocalCoords);

                // Check if the sector exists
                if (!forestSectors.ContainsKey(sectorCoords))
                {
                    // Create the new sector
                    forestSectors[sectorCoords] = ForestSectorUtils.CreateSector(sectorsParent, sectorCoords);
                }

                GameObject sectorParent = forestSectors[sectorCoords].sectorParent;
                Transform treeParent = sectorParent.transform.Find("TH_Trees_Surface");
                Transform grassParent = sectorParent.transform.Find("TH_Grass_Surface");
                Transform firefliesParent = sectorParent.transform.Find("TH_Fireflies_Surface");

                // Spawn the tree
                GameObject treeClone = Instantiate(treeTemplate);

                // Parent the tree
                treeClone.transform.SetParent(treeParent, false);

                // Remove quantum components to prevent weird interactions with the tree clones
                RemoveQuantumComponents(treeClone);

                // Add some random rotation to make the trees look more natural
                Vector3 randOffsets = new Vector3(
                    UnityEngine.Random.Range(-0.5f, 0.5f),
                    UnityEngine.Random.Range(-0.5f, 0.5f),
                    UnityEngine.Random.Range(-0.5f, 0.5f)
                );

                float randomScale = UnityEngine.Random.Range(0.7f, 1.4f);

                // Set position, rotation and scale
                treeClone.transform.position = detailWorldCoords;
                treeClone.transform.localRotation = Quaternion.Euler(detail.rotation.x + randOffsets.x, detail.rotation.y + randOffsets.y, detail.rotation.z + randOffsets.z);
                treeClone.transform.localScale = new Vector3(randomScale, randomScale, randomScale);

                foreach (var tracker in treeClone.GetComponentsInChildren<ShapeVisibilityTracker>(true))
                {
                    DestroyImmediate(tracker);
                }

                // Add a collider to the trees
                CapsuleCollider coll = treeClone.AddComponent<CapsuleCollider>();
                coll.enabled = false;
                coll.radius = 0.35f;
                coll.height = 20.0f;
                coll.center = Vector3.up * 7.0f;

                spawnedTrees.Add(treeClone);

                // Check to add the firefly particle effects
                if (index % 10 == 0) AddFireflies(treeClone.transform, firefliesParent);

                // Check to add the bird song audio source
                if (index % 30 == 0) BirdSongUtils.AddBirdSongAudioSource(treeClone.transform);

                // Increase index
                index++;

                /* ------------ */
                /* GRASS TUFTS */
                /* ------------*/

                // Spawn the grass tuft
                GameObject grassClone = Instantiate(grassTemplate);

                // Parent the tree
                grassClone.transform.SetParent(grassParent, false);

                randomScale = UnityEngine.Random.Range(0.8f, 1.2f);

                // Set position, rotation and scale
                grassClone.transform.position = detailWorldCoords;
                grassClone.transform.localRotation = Quaternion.Euler(detail.rotation.x, detail.rotation.y, detail.rotation.z);
                grassClone.transform.localScale = new Vector3(randomScale, randomScale, randomScale);

                grassClone.GetComponent<Renderer>()?.enabled = true;

                spawnedGrass.Add(grassClone);

                // Wait for next frame if the spawn batch size is reached to prevent freezing the game
                if (index % TREE_SPAWN_BATCH_SIZE == 0) yield return null;
            }

            ModHelper.Console.WriteLine("All trees, grass tufts and fireflies have been created successfully.", MessageType.Success);

            // Update the tree density
            string treeDensityPreset = ModHelper.Config.GetSettingsValue<string>("treeDensity");
            UpdatePropDensity(treeDensityPreset, "tree");

            // Update the state of tree colliders
            bool treeCollidersEnabled = ModHelper.Config.GetSettingsValue<string>("treeCollidersEnabled") == "Enabled";
            ToggleTreeHitboxes(treeCollidersEnabled);

            // Update sector based on whether the sector optimisation is enabled
            forestSectorOptimisationEnabled = ModHelper.Config.GetSettingsValue<string>("treeOcclusionOptimisation") == "Enabled";

            // Update the grass density
            string grassDensityPreset = ModHelper.Config.GetSettingsValue<string>("grassDensity");
            UpdatePropDensity(grassDensityPreset, "grass");

            // Update firefly visibility
            string fireflyEnabledState = ModHelper.Config.GetSettingsValue<string>("fireflyEnabled");
            firefliesEnabledAtNight = fireflyEnabledState == "Night" || fireflyEnabledState == "Day and Night";
            firefliesEnabledAtDay = fireflyEnabledState == "Day" || fireflyEnabledState == "Day and Night";

            // Update the firefly density
            string fireflyDensityPreset = ModHelper.Config.GetSettingsValue<string>("fireflyDensity");
            UpdatePropDensity(fireflyDensityPreset, "firefly");

            // Update the volume of the bird song
            float birdSongVolume = ModHelper.Config.GetSettingsValue<float>("birdSongVolume");
            BirdSongUtils.SetBirdSongVolume(birdSongVolume);

            // Add the landing site to the large geyser
            SpawnLandingPad();
        }

        private void OnEnterTimberHearth(SectorDetector detector)
        {
            // Should only load bundles if the player is entering Timber Hearth
            if (!timberHearthSector.ContainsOccupant(DynamicOccupant.Player)) return;
            // Load all the asset bundles
            foreach (string bundle in assetBundles) StreamingManager.LoadStreamingAssets(bundle);

            // Load the tree textures
            StreamingManager.LoadStreamingAssets("quantummoon/textures/props");
        }

        private void OnLeaveQuantumMoon(SectorDetector detector)
        {
            // Should only load bundles if the player is leaving the quantum moon
            if (quantumMoonSector.ContainsOccupant(DynamicOccupant.Player)) return;
            // Load all the asset bundles
            foreach (string bundle in assetBundles) StreamingManager.LoadStreamingAssets(bundle);

            // Load the tree textures
            StreamingManager.LoadStreamingAssets("quantummoon/textures/props");
        }

        void SpawnLandingPad()
        {
            LandingPadUtils.SetModDirectoryPath(ModHelper.Manifest.ModFolderPath);
            LandingPadUtils.SetModConsole(ModHelper.Console);

            // Load the landing pad model from the asset bundle
            LandingPadUtils.LoadLandingPadAssetBundle();

            // Spawn the landing pad
            LandingPadUtils.SpawnLandingPad(timberHearthSector.transform);

            // Update whether the geyser landing pad is enabled
            bool geyserLandingPadEnabled = ModHelper.Config.GetSettingsValue<string>("geyserLandingPadEnabled") == "Enabled";
            LandingPadUtils.ToggleLandingPadVisibility(geyserLandingPadEnabled);
        }

        void AddFireflies(Transform treeTransform, Transform fireflyHolder)
        {
            GameObject fireflyObj = new GameObject("Fireflies");
            fireflyObj.transform.SetParent(fireflyHolder, false);

            fireflyObj.transform.localPosition = treeTransform.localPosition + Vector3.up * 5.0f;
            fireflyObj.transform.localRotation = Quaternion.Euler(treeTransform.localRotation.x, treeTransform.localRotation.y, treeTransform.localRotation.z);
            fireflyObj.transform.localScale = Vector3.one;

            var ps = fireflyObj.AddComponent<ParticleSystem>();

            ps.Pause();

            var main = ps.main;
            main.loop = false;
            main.startLifetime = UnityEngine.Random.Range(4f, 10f);
            main.startSpeed = UnityEngine.Random.Range(0.1f, 0.3f);
            main.startSize = UnityEngine.Random.Range(0.02f, 0.04f);
            main.maxParticles = 60;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;

            var emission = ps.emission;
            emission.rateOverTime = 6f;

            var noise = ps.noise;
            noise.enabled = true;
            noise.scrollSpeed = 1.0f;
            noise.octaveCount = 4;
            noise.octaveScale = 0.7f;
            noise.positionAmount = 1.0f;

            var shape = ps.shape;
            shape.meshSpawnMode = ParticleSystemShapeMultiModeValue.Random;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(40.0f, 10.0f, 40.0f);

            var velocity = ps.velocityOverLifetime;
            velocity.enabled = true;
            velocity.y = 0.1f;

            Material fireflyMaterial = new Material(Shader.Find("Standard"));
            fireflyMaterial.EnableKeyword("_EMISSION");
            fireflyMaterial.SetColor("_EmissionColor", new Color(1f, 0.6f, 0f) * 2.0f);

            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            renderer.material = fireflyMaterial;

            spawnedFireflies.Add(ps);
        }

        private void ToggleTreeHitboxes(bool enabled)
        {
            // Loop over each tree and toggle its hitbox
            foreach (GameObject tree in spawnedTrees)
            {
                tree.GetComponent<CapsuleCollider>()?.enabled = enabled;
            } 
        }

        private void UpdatePropDensity(string densityDescriptor, string spawnType)
        {
            if (spawnedTrees == null && spawnType == "tree")
            {
                ModHelper.Console.WriteLine("spawnedTrees is not initialized yet.", MessageType.Warning);
                return;
            }

            if (spawnedGrass == null && spawnType == "grass")
            {
                ModHelper.Console.WriteLine("spawnedGrass is not initialized yet.", MessageType.Warning);
                return;
            }

            if (spawnedFireflies == null && spawnType == "firefly")
            {
                ModHelper.Console.WriteLine("spawnedFireflies is not initialized yet.", MessageType.Warning);
                return;
            }

            int propCount = 0;
            if (spawnType == "tree") propCount = spawnedTrees.Count;
            if (spawnType == "grass") propCount = spawnedGrass.Count;
            if (spawnType == "firefly") propCount = spawnedFireflies.Count;

            int density = 0;

            switch (densityDescriptor)
            {
                case "Ultra":   density = 1; break;
                case "High":    density = 2; break;
                case "Medium":  density = 3; break;
                case "Low":     density = 4; break;
                case "Hidden":  density = propCount * 2; break;
                default:
                    ModHelper.Console.WriteLine($"Unknown {spawnType} density setting: {density}", MessageType.Error);
                    return;
            }

            int spawnTicker = 0;

            for (int i = 0; i < propCount; i++)
            {
                if (spawnTicker >= density)
                {
                    if (spawnType == "tree") spawnedTrees[i].SetActive(true);
                    if (spawnType == "grass") spawnedGrass[i].SetActive(true);
                    if (spawnType == "firefly") spawnedFireflies[i].transform.gameObject.SetActive(true);

                    spawnTicker = 0;
                }
                else
                {
                    if (spawnType == "tree") spawnedTrees[i].SetActive(false);
                    if (spawnType == "grass") spawnedGrass[i].SetActive(false);
                    if (spawnType == "firefly") spawnedFireflies[i].transform.gameObject.SetActive(false);
                }

                spawnTicker++;
            }
        }

        private void RemoveQuantumComponents(GameObject obj)
        {
            foreach (var q in obj.GetComponentsInChildren<QuantumObject>(true)) Destroy(q);
            foreach (var q in obj.GetComponentsInChildren<SocketedQuantumObject>(true)) Destroy(q);
            foreach (var v in obj.GetComponentsInChildren<VisibilityObject>(true)) Destroy(v);
            foreach (var s in obj.GetComponentsInChildren<ShapeVisibilityTracker>(true)) Destroy(s);
        }

        public void Update()
        {
            if (!IN_SOLAR_SYSTEM) return;
            // Hide trees and grass which are far away and disable far away colliders to help improve performance
            // Starting Benchmark (No Mod):  ~100fps on planet, ~80fps off planet
            // No Optimisation Benchmark: ~60fps on planet, ~50fps off planet
            // Optimisation Benchmark: ~80fps on planet, ~60fps off planet
            UpdateSectors();

            // Control whether each firefly group is currently visible
            UpdateFireflies();

            // Scroll the cloud textures
            UpdateClouds();

            // Update the volumetric clouds
            UpdateVolumetricClouds();
        }

        private void UpdateSectors()
        {
            if (!forestSectorOptimisationEnabled)
            {
                foreach (KeyValuePair<Vector3Int, ForestSectorUtils.ForestSector> pair in forestSectors) pair.Value.sectorParent.SetActive(true);
                return;
            }

            // Get Timber Hearth
            AstroObject THAstroObject = Locator.GetAstroObject(AstroObject.Name.TimberHearth);
            // Get the current active camera
            OWCamera playerCamera = Locator.GetActiveCamera();
            // Get the player's surveyor probe
            SurveyorProbe playerProbe = Locator.GetProbe();

            if (!THAstroObject || !playerCamera) return;

            Vector3 playerCoordsTHSpace = THAstroObject.transform.InverseTransformPoint(playerCamera.transform.position);
            Vector3Int playerSectorCoords = ForestSectorUtils.GetSectorCoordsFromTHCoords(playerCoordsTHSpace);

            // Calculate the player's distance from Timber Hearth
            float playerTHDistance = playerCoordsTHSpace.magnitude;

            // Fill the array initially with the player's location
            Vector3Int[] cameraSectorLocations = { playerSectorCoords, playerSectorCoords, playerSectorCoords };

            // If the satellite exists, calculate its Timber Hearth sector grid coordinates
            if (THSatelliteObject)
            {
                Vector3 satelliteCoordsTHSpace = THAstroObject.transform.InverseTransformPoint(THSatelliteObject.transform.position);
                Vector3Int satelliteSectorCoords = ForestSectorUtils.GetSectorCoordsFromTHCoords(satelliteCoordsTHSpace);
                // Add the satellites sector location to the camera locations list
                cameraSectorLocations[1] = satelliteSectorCoords;
            }

            // If the probe exists, calculate its Timber Hearth sector grid coordinates
            if (playerProbe)
            {
                Vector3 probeCoordsTHSpace = THAstroObject.transform.InverseTransformPoint(playerProbe.transform.position);
                Vector3Int probeSectorCoords = ForestSectorUtils.GetSectorCoordsFromTHCoords(probeCoordsTHSpace);
                // Add the probes sector location to the camera locations list
                cameraSectorLocations[2] = probeSectorCoords;
            }

            foreach (KeyValuePair<Vector3Int, ForestSectorUtils.ForestSector> pair in forestSectors)
            {
                // Occlusion only occurs when neither the probe, satellite or player can see the tree group
                bool isVisible = ForestSectorUtils.IsSectorVisible(pair.Value, cameraSectorLocations, playerTHDistance);
                pair.Value.sectorParent.SetActive(isVisible);
            }
        }

        private void UpdateFireflies()
        {
            // Get the sun and Timber Hearth's world position
            AstroObject THAstroObject = Locator.GetAstroObject(AstroObject.Name.TimberHearth);
            AstroObject sunAstroObject = Locator.GetAstroObject(AstroObject.Name.Sun);

            OWRigidbody playerBody = Locator.GetPlayerBody();

            // If Timber Hearth, the sun or the player cannot be found then skip
            if (!THAstroObject || !sunAstroObject || !playerBody) return;

            Vector3 THPosition = THAstroObject.transform.position;
            Vector3 sunPos = sunAstroObject.transform.position;

            // Calculate the vector from Timber Hearth to the sun (no need to normalise)
            Vector3 sunDirFromTH = sunPos - THPosition;

            foreach (ParticleSystem fireflyPS in spawnedFireflies)
            {
                // Check whether the firefly effect is close enough to be enabled
                float distSqr = (fireflyPS.transform.position - playerBody.transform.position).sqrMagnitude;
                bool withinRange = distSqr < MAX_FIREFLY_DISTANCE * MAX_FIREFLY_DISTANCE;

                // Check if it is currently night, if not then disable
                Vector3 THWorldNormal = fireflyPS.transform.position - THPosition;

                // Calculate the dot product
                float dot = Dot(sunDirFromTH, THWorldNormal);
                bool isNight = dot < 0.0f;

                bool enabledAtNight = isNight && firefliesEnabledAtNight;
                bool enabledAtDay = !isNight && firefliesEnabledAtDay;

                bool isEnabled = withinRange && (enabledAtNight || enabledAtDay);

                // Get the main section of the particle system
                var main = fireflyPS.main;

                if (isEnabled && !main.loop)
                {
                    // Play the particle system
                    fireflyPS.Play();

                    // Enable looping
                    main.loop = true;
                }

                if (!isEnabled)
                {
                    // Disable looping
                    main.loop = false;

                    // Pause the particle system if there are no longer any particles left
                    if (fireflyPS.particleCount <= 0) fireflyPS.Pause();
                }
            }
        }

        private void UpdateClouds()
        {
            if (cloudObjects == null) return;

            Transform activeCamTransform = Locator.GetActiveCamera()?.transform;
            Transform timberHearthTransform = Locator.GetAstroObject(AstroObject.Name.TimberHearth)?.transform;

            float playerTHDistance = 0.0f;

            if (activeCamTransform != null && timberHearthTransform != null)
            {
                playerTHDistance = Vector3.Distance(activeCamTransform.position, timberHearthTransform.position);
                playerTHDistance -= CloudUtils.MAX_CLOUD_SPHERE_RADIUS - 10.0f;
                playerTHDistance = Mathf.Clamp01(playerTHDistance * 0.01f);
            }

            for (int i = 0; i < cloudObjects.Count; i++)
            {
                try
                {
                    Material cloudMaterial = cloudObjects[i].Item1.transform.GetComponent<MeshRenderer>().material;
                    cloudMaterial?.mainTextureOffset = new Vector2(Time.time * cloudObjects[i].Item2, 0);

                    // Only show in facing clouds when the player is in the atmosphere
                    if (cloudObjects[i].Item1.name.Contains("_In")) cloudMaterial.color = new Color(1.0f, 1.0f, 1.0f, 1.0f - playerTHDistance);

                    // When the player is below the cloud layer, then each of the 3 cloud layers are spaced apart
                    float baseScale = CloudUtils.MAX_CLOUD_SPHERE_RADIUS;
                    float groundScale = baseScale + Mathf.Floor(i / 2.0f) * 15.0f;

                    float scaleWithDistance = Mathf.Lerp(groundScale, baseScale, playerTHDistance);

                    cloudObjects[i].Item1.transform.localScale = Vector3.one * scaleWithDistance;
                }
                catch
                {
                    // This occurs when the player quits the game to the main menu as the cloud gameobjects are all null
                    continue;
                }
            }
        }

        private void UpdateVolumetricClouds()
        {
            if (volumetricCloudObjects == null) return;
            if (volumetricCloudObjects.Count == 0) return;

            // Calculate the cloud movement timer
            cloudShaderTimer += Time.deltaTime / 1320.0f; // 22 minutes in seconds = 1320
            cloudShaderTimer %= 2.0f; // Wraps the timer to prevent any unexpected behaviour (mainly a safety feature, shouldn't be needed)
            float scaledCloudShaderTimer = cloudShaderTimer * 1100.0f;

            // If dynamic weather is enabled, then update the cloud shader with the current weather values
            if (dynamicWeatherEnabled)
            {
                float scaledWeatherTimer = scaledCloudShaderTimer * 0.01f;

                dynamicCloudCoverageThreshold = Mathf.PerlinNoise(dynamicWeatherSeed * 2.494f + scaledWeatherTimer, 0.0f) * 0.5f + 0.5f;
                dynamicCloudTurbulenceStrength = Mathf.PerlinNoise(dynamicWeatherSeed * 0.5494f + scaledWeatherTimer * 0.7f, 0.0f) * 80.0f;
                dynamicCloudSize = Mathf.PerlinNoise(dynamicWeatherSeed + scaledWeatherTimer * 0.3f, 0.0f) + 0.5f;

                // Thick clouds means more rain, so we can use the cloud coverage threshold to determine the rain intensity
                // dynamicCloudCoverageThreshold can vary between 0.5f and 1.0f
                /*float rainDensity = Mathf.Clamp01(1.0f - dynamicCloudCoverageThreshold) * 2.0f;

                // If the rain density goes above the threshold then it rains
                if (rainDensity > rainDensityThreshold)
                {
                    isRaining = true;
                    rainDensityThreshold = UnityEngine.Random.Range(0.75f, 0.99f);
                }

                // Check to stop raining
                if (isRaining && rainDensity <= rainDensityStopThreshold)
                {
                    isRaining = false;
                    rainDensityStopThreshold = UnityEngine.Random.Range(0.3f, 0.5f);
                }*/

                // Clamp the values to ensure they are within the expected range
                dynamicCloudCoverageThreshold = Mathf.Clamp(dynamicCloudCoverageThreshold, 0.5f, 1.0f);
                dynamicCloudTurbulenceStrength = Mathf.Clamp(dynamicCloudTurbulenceStrength, 0.0f, 80.0f);
                dynamicCloudSize = Mathf.Clamp(dynamicCloudSize, 0.5f, 1.5f);
            }

            Transform sunTransform = Locator.GetSunTransform();
            
            var sunLight = Locator.GetSunController()._sunLight._sunLight;
            var moonPos = Locator.GetAstroObject(AstroObject.Name.TimberHearth)._moon.transform.position;
            var thAmbient = Locator.GetAstroObject(AstroObject.Name.TimberHearth).transform.Find("AmbientLight_TH").GetComponent<Light>().intensity;

            Vector4 sunlightColour = new Vector4(sunLight.color.r, sunLight.color.g, sunLight.color.b, 1.0f);
            sunlightColour = (sunlightColour + Vector4.one) * 0.5f; // Shift the sun colour more towards white
            sunlightColour *= sunLight.intensity;

            for (int i = 0; i < volumetricCloudObjects.Count; i++)
            {
                try
                {
                    (GameObject cloudGO, GameObject shadowCloudGO) = volumetricCloudObjects[i];

                    Transform cloud = cloudGO.transform;
                    Transform shadowCloud = shadowCloudGO?.transform;

                    // Get the cloud's material
                    Material mat = cloud.GetComponent<MeshRenderer>().material;

                    Vector4 CloudPosition = new Vector4(cloud.position.x, cloud.position.y, cloud.position.z, 1.0f);

                    Vector3 THToSun = sunTransform.position - cloud.position;
                    Vector4 sunDirection = new Vector4(THToSun.x, THToSun.y, THToSun.z, 0.0f);
                    
                    if (mat != null)
                    {
                        mat.SetVector("_Center", CloudPosition);
                        mat.SetVector("_SunDirection", sunDirection);
                        mat.SetVector("_MoonPosition", moonPos);

                        mat.SetVector("_SunColor", sunlightColour);
                        mat.SetFloat("_AmbientStrength", thAmbient / 50);
                        mat.SetVector("_MoonPosition", moonPos);

                        mat.SetFloat("_CloudTime", scaledCloudShaderTimer);

                        mat.SetFloat("_CloudScale", dynamicCloudSize);
                        mat.SetFloat("_DensityThreshold", dynamicCloudCoverageThreshold);
                        mat.SetFloat("_WarpStrength", dynamicCloudTurbulenceStrength);
                    }

                    // Get the cloud's shadow material (if one exists)
                    Material shadowMat = shadowCloud?.GetComponent<MeshRenderer>()?.material;

                    if (shadowMat != null)
                    {
                        shadowMat.SetVector("_Center", CloudPosition);
                        shadowMat.SetVector("_SunDirection", sunDirection);

                        shadowMat.SetFloat("_CloudTime", scaledCloudShaderTimer);

                        shadowMat.SetFloat("_CloudScale", dynamicCloudSize);
                        shadowMat.SetFloat("_DensityThreshold", dynamicCloudCoverageThreshold);
                        shadowMat.SetFloat("_WarpStrength", dynamicCloudTurbulenceStrength);
                    }
                }
                catch
                {
                    continue;
                }
            }
        }

        private float Dot(Vector3 a, Vector3 b)
        {
            // Compute the dot product between vector a and b
            return (a.x * b.x + a.y * b.y + a.z * b.z);
        }

        // Overrride the GetApi method to return an instance of TimberHearthForestAPI
        public override object GetApi()
        {
            return new TimberHearthForestAPI(this);
        }

        /* --------------------- */
        /*   MOD API FUNCTIONS   */
        /* --------------------- */

        // ---- MOD SETTINGS API FUNCTIONS ----

        public bool GetSettingsLocked() => settingsLocked;
        public void SetSettingsLocked(bool locked) => settingsLocked = locked;

        public bool GetTreeCollidersEnabled() => spawnedTrees[0]?.GetComponent<CapsuleCollider>()?.enabled ?? false;
        public void SetTreeCollidersEnabled(bool enabled) => ToggleTreeHitboxes(enabled);

        public void SetRegularCloudDensityPreset(string cloudDensityPreset) => UpdateCloudDensity(cloudDensityPreset, false);
        public void SetTreeDensityPreset(string treeDensityPreset) => UpdatePropDensity(treeDensityPreset, "tree");
        public void SetGrassDensityPreset(string grassDensityPreset) => UpdatePropDensity(grassDensityPreset, "grass");
        public void SetFireflyDensityPreset(string fireflyDensityPreset) => UpdatePropDensity(fireflyDensityPreset, "firefly");

        public bool GetFireflyVisibilityAtNight() => firefliesEnabledAtNight;
        public void SetFireflyVisibilityAtNight(bool enabled) => firefliesEnabledAtNight = enabled;
        public bool GetFireflyVisibilityAtDay() => firefliesEnabledAtDay;
        public void SetFireflyVisibilityAtDay(bool enabled) => firefliesEnabledAtDay = enabled;

        public float GetTotalTreeCount() => spawnedTrees.Count;
        public float GetActiveTreeCount() => spawnedTrees.Count(tree => tree.activeInHierarchy);
        public float GetTotalGrassCount() => spawnedGrass.Count;
        public float GetActiveGrassCount() => spawnedGrass.Count(grass => grass.activeInHierarchy);
        public float GetTotalFireflyCount() => spawnedFireflies.Count;
        public float GetActiveFireflyCount() => spawnedFireflies.Count(firefly => firefly.transform.gameObject.activeInHierarchy);

        public bool GetTreeOptimisationEnabled() => forestSectorOptimisationEnabled;
        public void SetTreeOptimisationEnabled(bool enabled) => forestSectorOptimisationEnabled = enabled;

        public void SetLandingPadEnabled(bool enabled) => LandingPadUtils.ToggleLandingPadVisibility(enabled);

        public void SetBirdSongVolume(float volume) => BirdSongUtils.SetBirdSongVolume(volume);

        // ---- GENERAL VOLUMETRIC CLOUD API FUNCTIONS ----

        public bool GetVolumetricCloudSettingsLocked() => volumetricCloudSettingsLocked;
        public void SetVolumetricCloudSettingsLocked(bool locked) => volumetricCloudSettingsLocked = locked;

        public bool GetVolumetricCloudsEnabled()
        {
            if (volumetricCloudObjects.Count == 0) return false;

            GameObject volCloud = volumetricCloudObjects[0].Item1;
            if (volCloud == null) return false;

            return volCloud.activeInHierarchy;
        }

        public void SetVolumetricCloudsEnabled(bool enabled)
        {
            foreach ((GameObject cloud, GameObject shadowCloud) in volumetricCloudObjects)
            {
                cloud?.SetActive(enabled);
                shadowCloud?.SetActive(enabled);
            }

            UpdateCloudDensity("Hidden", true);
        }

        public float GetVolumetricCloudErosionStrength()
        {
            if (volumetricCloudObjects.Count == 0) return 0.0f;

            GameObject volCloud = volumetricCloudObjects[0].Item1;
            if (volCloud == null) return 0.0f;

            return volCloud.GetComponent<MeshRenderer>()?.material.GetFloat("_ErosionStrength") ?? 0.0f;
        }

        public void SetVolumetricCloudErosionStrength(float strength)
        {
            foreach ((GameObject cloud, GameObject shadowCloud) in volumetricCloudObjects)
            {
                Material cloudMat = cloud.GetComponent<MeshRenderer>()?.material;
                if (cloudMat != null) cloudMat.SetFloat("_ErosionStrength", strength);

                Material cloudShadowMat = shadowCloud?.GetComponent<MeshRenderer>()?.material;
                if (cloudShadowMat != null) cloudShadowMat.SetFloat("_ErosionStrength", strength);
            }
        }

        public float GetVolumetricCloudOuterRadius()
        {
            if (volumetricCloudObjects.Count == 0) return 0.0f;

            GameObject volCloud = volumetricCloudObjects[0].Item1;
            if (volCloud == null) return 0.0f;

            return volCloud.GetComponent<MeshRenderer>()?.material.GetFloat("_OuterRadius") ?? 0.0f;
        }

        public void SetVolumetricCloudOuterRadius(float radius)
        {
            if (radius < 0.001f) radius = 0.001f;

            foreach ((GameObject cloud, GameObject shadowCloud) in volumetricCloudObjects)
            {
                Material cloudMat = cloud.GetComponent<MeshRenderer>()?.material;
                if (cloudMat != null) cloudMat.SetFloat("_OuterRadius", radius);

                Material cloudShadowMat = shadowCloud?.GetComponent<MeshRenderer>()?.material;
                if (cloudShadowMat != null) cloudShadowMat.SetFloat("_OuterRadius", radius);

                cloud?.transform.localScale = Vector3.one * radius * 1.5f;
                shadowCloud?.transform.localScale = Vector3.one * radius * 1.5f;
            }
        }

        public float GetVolumetricCloudInnerRadius()
        {
            if (volumetricCloudObjects.Count == 0) return 0.0f;

            GameObject volCloud = volumetricCloudObjects[0].Item1;
            if (volCloud == null) return 0.0f;

            return volCloud.GetComponent<MeshRenderer>()?.material.GetFloat("_InnerRadius") ?? 0.0f;
        }

        public void SetVolumetricCloudInnerRadius(float radius)
        {
            if (radius < 0.001f) radius = 0.001f;

            foreach ((GameObject cloud, GameObject shadowCloud) in volumetricCloudObjects)
            {
                Material cloudMat = cloud.GetComponent<MeshRenderer>()?.material;
                if (cloudMat != null) cloudMat.SetFloat("_InnerRadius", radius);

                Material cloudShadowMat = shadowCloud?.GetComponent<MeshRenderer>()?.material;
                if (cloudShadowMat != null) cloudShadowMat.SetFloat("_InnerRadius", radius);
            }
        }

        public float GetVolumetricCloudLightAbsorptionThroughCloud()
        {
            if (volumetricCloudObjects.Count == 0) return 0.0f;

            GameObject volCloud = volumetricCloudObjects[0].Item1;
            if (volCloud == null) return 0.0f;

            return volCloud.GetComponent<MeshRenderer>()?.material.GetFloat("_LightAbsorptionThroughCloud") ?? 0.0f;
        }

        public void SetVolumetricCloudLightAbsorptionThroughCloud(float absorption)
        {
            foreach ((GameObject cloud, GameObject shadowCloud) in volumetricCloudObjects)
            {
                Material cloudMat = cloud.GetComponent<MeshRenderer>()?.material;
                if (cloudMat != null) cloudMat.SetFloat("_LightAbsorptionThroughCloud", absorption);
            }
        }

        public float GetVolumetricCloudLightAbsorptionTowardsSun()
        {
            if (volumetricCloudObjects.Count == 0) return 0.0f;

            GameObject volCloud = volumetricCloudObjects[0].Item1;
            if (volCloud == null) return 0.0f;

            return volCloud.GetComponent<MeshRenderer>()?.material.GetFloat("_LightAbsorptionTowardsSun") ?? 0.0f;
        }

        public void SetVolumetricCloudLightAbsorptionTowardsSun(float absorption)
        {
            foreach ((GameObject cloud, GameObject shadowCloud) in volumetricCloudObjects)
            {
                Material cloudMat = cloud.GetComponent<MeshRenderer>()?.material;
                if (cloudMat != null) cloudMat.SetFloat("_LightAbsorptionTowardsSun", absorption);
            }
        }

        public bool GetVolumetricCloudShadowsEnabled()
        {
            if (volumetricCloudObjects.Count == 0) return false;

            GameObject shadowCloud = volumetricCloudObjects[0].Item2;
            if (shadowCloud == null) return false;

            CloudShadowInjector shadowInjector = shadowCloud?.GetComponent<CloudShadowInjector>();
            if (shadowInjector == null) return false;

            return shadowInjector.AreShadowsEnabled();
        }

        public void SetVolumetricCloudShadowsEnabled(bool enabled)
        {
            foreach ((GameObject cloud, GameObject shadowCloud) in volumetricCloudObjects)
            {
                CloudShadowInjector shadowInjector = shadowCloud?.GetComponent<CloudShadowInjector>();
                if (shadowInjector != null)
                {
                    if (enabled)
                    {
                        shadowInjector.EnabledShadows();
                    }
                    else
                    {
                        shadowInjector.DisableShadows();
                    }
                }
            }
        }

        // VOLUMETRIC CLOUD DYNAMIC WEATHER API FUNCTIONS

        public float GetVolumetricCloudScale() => dynamicCloudSize;

        public void SetVolumetricCloudScale(float scale)
        {
            dynamicCloudSize = scale;

            foreach ((GameObject cloud, GameObject shadowCloud) in volumetricCloudObjects)
            {
                Material cloudMat = cloud.GetComponent<MeshRenderer>()?.material;
                if (cloudMat != null) cloudMat.SetFloat("_CloudScale", dynamicCloudSize);

                Material cloudShadowMat = shadowCloud?.GetComponent<MeshRenderer>()?.material;
                if (cloudShadowMat != null) cloudShadowMat.SetFloat("_CloudScale", dynamicCloudSize);
            }
        }

        public float GetVolumetricCloudCoverage() => dynamicCloudCoverageThreshold;

        public void SetVolumetricCloudCoverage(float coverage)
        {
            dynamicCloudCoverageThreshold = coverage;

            foreach ((GameObject cloud, GameObject shadowCloud) in volumetricCloudObjects)
            {
                Material cloudMat = cloud.GetComponent<MeshRenderer>()?.material;
                if (cloudMat != null) cloudMat.SetFloat("_DensityThreshold", dynamicCloudCoverageThreshold);

                Material cloudShadowMat = shadowCloud?.GetComponent<MeshRenderer>()?.material;
                if (cloudShadowMat != null) cloudShadowMat.SetFloat("_DensityThreshold", dynamicCloudCoverageThreshold);
            }
        }

        public float GetVolumetricCloudTurbulence() => dynamicCloudTurbulenceStrength;

        public void SetVolumetricCloudTurbulence(float turbulence)
        {
            dynamicCloudTurbulenceStrength = turbulence;

            foreach ((GameObject cloud, GameObject shadowCloud) in volumetricCloudObjects)
            {
                Material cloudMat = cloud.GetComponent<MeshRenderer>()?.material;
                if (cloudMat != null) cloudMat.SetFloat("_WarpStrength", dynamicCloudTurbulenceStrength);

                Material cloudShadowMat = shadowCloud?.GetComponent<MeshRenderer>()?.material;
                if (cloudShadowMat != null) cloudShadowMat.SetFloat("_WarpStrength", dynamicCloudTurbulenceStrength);
            }
        }

        public bool GetDynamicWeatherEnabled() => dynamicWeatherEnabled;
        public void SetDynamicWeatherEnabled(bool enabled) => dynamicWeatherEnabled = enabled;

    }

}
