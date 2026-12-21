using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

public partial class SteeringWheel : MonoBehaviour
{
    [Tooltip("Vehicle connected to this steering wheel")]
    public MovableVehicle connectedVeh;


    [Tooltip("Local axis the steering wheel turns around: 0 = X, 1 = Y, 2 = Z.")]
    [Range(0, 2)]
    public byte axis = 0;

    [Tooltip("Degrees the steering wheel turns at full steering input (negative to invert).")]
    [Range(-90, 90)]
    public float rotationMultiplier = 45;

}


#if UNITY_EDITOR
[CustomEditor(typeof(SteeringWheel))]
public class SteeringWheelEditor : Editor
{
    public override void OnInspectorGUI()
    {

        SteeringWheel myScript = (SteeringWheel)target;

        //the hands show on the steering wheel in the Scene view: a prefab picked in the Project window isn't shown there
        bool shown = !EditorUtility.IsPersistent(myScript);
        using (new EditorGUI.DisabledScope(!shown || Application.isPlaying))
            if (GUILayout.Button(new GUIContent("Enable / Disable hands placement checker", shown ? "The driver's hands on the steering wheel, in the Scene view."
                    : "Open the prefab, or put it in a scene: the hands show on the steering wheel there.")))
                ToggleHandsPlacementChecker(myScript);


        DrawDefaultInspector();
    }

    /// <summary>The hands placement checker of the steering wheel on or off: one at a time, in the scene of the wheel (Prefab Mode too)</summary>
    static void ToggleHandsPlacementChecker(SteeringWheel wheel)
    {
        var existing = Resources.FindObjectsOfTypeAll<HandsPlacementCheckerSteeringWheel>();
        HandsPlacementCheckerSteeringWheel mine = null;
        foreach (var c in existing)
        {
            if (c == null || EditorUtility.IsPersistent(c)) continue;
            if (c.attached_sw == wheel) { mine = c; continue; }
            DestroyImmediate(c.gameObject);
        }

        if (mine != null)
        {
            DestroyImmediate(mine.gameObject);
        }
        else
        {
            var checker = Instantiate(EditorAssetFinder.Find<GameObject>("HandsPlacementChecker_SteeringWheel"))
                .GetComponent<HandsPlacementCheckerSteeringWheel>();
            checker.attached_sw = wheel;
            if (wheel.gameObject.scene.IsValid())
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(checker.gameObject, wheel.gameObject.scene);//else it would be in the scene behind Prefab Mode
        }
    }
}

#endif