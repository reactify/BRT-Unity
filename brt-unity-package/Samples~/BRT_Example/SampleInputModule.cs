using System;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Gives the EventSystem the UI input module for the project's input handling: the Input System
/// package's if it's active, otherwise the Input Manager's.
/// </summary>
[RequireComponent(typeof(EventSystem))]
public class SampleInputModule : MonoBehaviour
{
    private void Awake()
    {
        if (GetComponent<BaseInputModule>() != null)
            return;

#if ENABLE_INPUT_SYSTEM
        // By name, so the sample compiles without the package
        var type = Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
        if (type != null)
        {
            var module = gameObject.AddComponent(type);
            type.GetMethod("AssignDefaultActions")?.Invoke(module, null);
            return;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        gameObject.AddComponent<StandaloneInputModule>();
#else
        Debug.LogWarning("The sample's UI needs the Input System package or the Input Manager.");
#endif
    }
}
