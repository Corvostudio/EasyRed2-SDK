using System.Collections;
using System.Collections.Generic;
using UnityEngine;

#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
#endif

public partial class AmmoBeltsFPSManager : MonoBehaviour
{
    [Tooltip("Belts or magazines this weapon shows in first person: one entry each.")]
    public FPSMagManager[] compatibleMagazines;
}

[System.Serializable]
public class FPSMagManager
{
    [Tooltip("ID of the magazine this entry is for.")]
    public string mag_id;
    [Tooltip("Objects shown while this magazine is installed.")]
    public GameObject[] enableOnSetMag;
    [Tooltip("Rounds of the belt, hidden one by one as the ammo runs out (element 0 is the last one left).")]
    public GameObject[] individualBullets;
    [Tooltip("Check if the fire animation moves every round to the place of the one before it: one more round stays visible, so the end of the belt does not jump at each shot.")]
    public bool fireAnimAdvancesBelt;
    [Tooltip("Partial reload animation used with this magazine (optional).")]
    public string override_reload_anim_partial;
    [Tooltip("Full reload animation used with this magazine (optional).")]
    public string override_reload_anim_full;
    [Tooltip("[Optional] Reload sounds used with this magazine (partial / full). Empty = the magazine own sound, then the weapon reload sound.")]
    public AudioClip override_reload_sound_partial;
    public AudioClip override_reload_sound_full;

    public void Show(bool show)
    {
        foreach (GameObject go in enableOnSetMag)
            go.SetActive(show);
    }
}

#if UNITY_EDITOR

[CustomEditor(typeof(AmmoBeltsFPSManager))]
public class AmmoBeltsFPSManagerEditor : Editor
{
    private void OnEnable()
    {
        EditorSceneManager.sceneSaving += OnSceneSaving;
        PrefabStage.prefabSaving += OnPrefabSaving;
    }

    private void OnDisable()
    {
        EditorSceneManager.sceneSaving -= OnSceneSaving;
        PrefabStage.prefabSaving -= OnPrefabSaving;
    }

    private void OnSceneSaving(Scene scene, string path) => ResetAllBullets();
    private void OnPrefabSaving(GameObject prefab) => ResetAllBullets();

    private void ResetAllBullets()
    {
        AmmoBeltsFPSManager manager = target as AmmoBeltsFPSManager;
        if (manager == null || manager.compatibleMagazines == null) return;

        foreach (FPSMagManager mag in manager.compatibleMagazines)
        {
            if (mag == null || mag.individualBullets == null) continue;
            foreach (GameObject bullet in mag.individualBullets)
            {
                if (bullet != null && !bullet.activeSelf)
                {
                    bullet.SetActive(true);
                    EditorUtility.SetDirty(bullet);
                }
            }
        }
    }

    public override void OnInspectorGUI()
    {
        AmmoBeltsFPSManager manager = (AmmoBeltsFPSManager)target;
        if (!manager.GetComponent<AutomaticGunWithAmmoBelt>())
        {
            EditorGUILayout.HelpBox("Missing or unlinked AutomaticGunWithAmmoBelt!",MessageType.Error);
        }


        DrawDefaultInspector();

        if (manager.compatibleMagazines == null || manager.compatibleMagazines.Length == 0)
            return;

        EditorGUILayout.Space();

        EditorGUILayout.LabelField("Bullet Count Preview (editor only)", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox("Bullets are reset to all-active on save / validate.", MessageType.Info);

        foreach (FPSMagManager mag in manager.compatibleMagazines)
        {
            if (mag == null || mag.individualBullets == null || mag.individualBullets.Length == 0)
                continue;

            int max = mag.individualBullets.Length;
            int currentCount = CountActive(mag);
            string label = string.IsNullOrEmpty(mag.mag_id) ? "Bullets" : mag.mag_id;

            EditorGUI.BeginChangeCheck();
            int newCount = EditorGUILayout.IntSlider(label, currentCount, 0, max);
            if (EditorGUI.EndChangeCheck() && newCount != currentCount)
            {
                for (int i = 0; i < max; i++)
                {
                    GameObject bullet = mag.individualBullets[i];
                    if (bullet == null) continue;
                    Undo.RecordObject(bullet, "Update Bullet Count");
                    bullet.SetActive(i < newCount);
                    EditorUtility.SetDirty(bullet);
                }
            }
        }
    }

    private int CountActive(FPSMagManager mag)
    {
        int count = 0;
        foreach (GameObject b in mag.individualBullets)
            if (b != null && b.activeSelf) count++;
        return count;
    }
}
#endif