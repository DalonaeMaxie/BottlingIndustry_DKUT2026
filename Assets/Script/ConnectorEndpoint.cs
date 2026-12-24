using System;
using System.Linq.Expressions;
using System.Reflection;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.XR;

public class ConnectorEndpoint : MonoBehaviour
{
    public enum PortGender { MalePlug, FemaleReceptacle }

    private static ConnectorEndpoint selectedEndpoint;
    private static ConnectorEndpoint feedbackEndpoint;
    private static string interactionFeedback;
    private static float feedbackExpiry;

    private Transform originalPlugParent;
    private Vector3 originalPlugLocalPosition;
    private Quaternion originalPlugLocalRotation;
    private Vector3 originalPlugLocalScale;
    private object xrSelectEvent;
    private Delegate xrSelectListener;
    private const float FeedbackDuration = 4f;

    [Header("Industrial Specification (Auto-Imported from Blender)")]
    public string connectorStandard;   // e.g., "M12_4Pin", "HARTING_Han10B", "TriClamp_1.5in"
    public string keyingCode;          // e.g., "D-Coded", "L-Coded", "A-Coded", "BSPP_1/2"
    public string signalMedium;        // e.g., "PROFINET_HMI_Data", "3Phase_400VAC_VFD1"
    public PortGender gender;
    public float outerDiameterMm = 8f;

    [Header("Hierarchy & State")]
    [Tooltip("For MalePlugs: the root transform moved when snapped or grabbed.")]
    public Transform movablePlugRoot;
    public ConnectorEndpoint connectedEndpoint;
    public DynamicCableAssembly parentCable;

    [Header("Events")]
    public UnityEvent<ConnectorEndpoint> onConnected;
    public UnityEvent onDisconnected;

    public bool IsConnected => connectedEndpoint != null;

    private void Awake()
    {
        parentCable ??= GetComponentInParent<DynamicCableAssembly>();
        if (gender == PortGender.MalePlug)
        {
            if (movablePlugRoot == null)
                movablePlugRoot = transform;
            originalPlugParent = movablePlugRoot.parent;
            originalPlugLocalPosition = movablePlugRoot.localPosition;
            originalPlugLocalRotation = movablePlugRoot.localRotation;
            originalPlugLocalScale = movablePlugRoot.localScale;
        }

        EnsureInteractionCollider();
        AddVrInteraction();
    }

    private void OnMouseDown()
    {
        if (XRSettings.isDeviceActive || GUIUtility.hotControl != 0)
            return;
        if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
            return;

        HandleSelection();
    }

    private void OnGUI()
    {
        if (XRSettings.isDeviceActive || feedbackEndpoint != this || Time.unscaledTime > feedbackExpiry)
            return;

        const float width = 360f;
        const float height = 48f;
        GUI.Box(new Rect((Screen.width - width) * 0.5f, Screen.height - height - 24f, width, height), interactionFeedback);
    }

    private void EnsureInteractionCollider()
    {
        if (GetComponent<Collider>() != null)
            return;

        Renderer[] renderers = GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0)
        {
            Debug.LogWarning($"[{nameof(ConnectorEndpoint)}] '{name}' has no collider or renderer and cannot be selected.", this);
            return;
        }

        Bounds bounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
            bounds.Encapsulate(renderers[i].bounds);

        BoxCollider interactionCollider = gameObject.AddComponent<BoxCollider>();
        interactionCollider.center = transform.InverseTransformPoint(bounds.center);
        Vector3 scale = transform.lossyScale;
        interactionCollider.size = new Vector3(
            bounds.size.x / Mathf.Max(0.0001f, Mathf.Abs(scale.x)),
            bounds.size.y / Mathf.Max(0.0001f, Mathf.Abs(scale.y)),
            bounds.size.z / Mathf.Max(0.0001f, Mathf.Abs(scale.z)));
    }

    private void AddVrInteraction()
    {
        Type interactableType = Type.GetType(
            "UnityEngine.XR.Interaction.Toolkit.Interactables.XRSimpleInteractable, Unity.XR.Interaction.Toolkit");
        if (interactableType == null || !typeof(Component).IsAssignableFrom(interactableType))
        {
            Debug.LogError($"[{nameof(ConnectorEndpoint)}] XR Simple Interactable was not found; VR connector interaction is unavailable.", this);
            return;
        }

        Component interactable = GetComponent(interactableType);
        if (interactable == null)
            interactable = gameObject.AddComponent(interactableType);

        PropertyInfo selectEnteredProperty = interactableType.GetProperty("selectEntered");
        xrSelectEvent = selectEnteredProperty?.GetValue(interactable);
        MethodInfo addListenerMethod = xrSelectEvent?.GetType().GetMethod("AddListener");
        MethodInfo invokeMethod = addListenerMethod?.GetParameters()[0].ParameterType.GetMethod("Invoke");
        MethodInfo callback = GetType().GetMethod(nameof(OnXrSelectEntered), BindingFlags.Instance | BindingFlags.NonPublic);
        if (invokeMethod == null || callback == null)
        {
            Debug.LogWarning($"[{nameof(ConnectorEndpoint)}] Could not register VR selection for '{name}'.", this);
            return;
        }

        ParameterInfo[] parameters = invokeMethod.GetParameters();
        if (parameters.Length != 1)
        {
            Debug.LogWarning($"[{nameof(ConnectorEndpoint)}] Unexpected VR selection event signature on '{name}'.", this);
            return;
        }

        ParameterExpression listenerParameter = Expression.Parameter(parameters[0].ParameterType);
        MethodCallExpression callbackBody = Expression.Call(
            Expression.Constant(this), callback,
            Expression.Convert(listenerParameter, typeof(object)));
        xrSelectListener = Expression.Lambda(addListenerMethod.GetParameters()[0].ParameterType,
            callbackBody, listenerParameter).Compile();
        addListenerMethod.Invoke(xrSelectEvent, new object[] { xrSelectListener });
    }

    private void OnXrSelectEntered(object args)
    {
        HandleSelection();
    }

    private void HandleSelection()
    {
        if (IsConnected)
        {
            ConnectorEndpoint disconnectedEndpoint = connectedEndpoint;
            Disconnect();
            SetFeedback($"Disconnected {name}.");
            if (selectedEndpoint == this || selectedEndpoint == disconnectedEndpoint)
                selectedEndpoint = null;
            return;
        }

        if (selectedEndpoint == null)
        {
            selectedEndpoint = this;
            if (parentCable != null)
                parentCable.DeployFromRack();
            SetFeedback($"Selected {name}. Select a compatible connector endpoint to connect.");
            return;
        }

        if (selectedEndpoint == this)
        {
            selectedEndpoint = null;
            SetFeedback("Connector selection cancelled.");
            return;
        }

        ConnectorEndpoint source = selectedEndpoint;
        if (source.TryConnectTo(this, out string feedback))
        {
            selectedEndpoint = null;
            SetFeedback($"Connected {source.name} to {name}.");
        }
        else
        {
            SetFeedback(feedback);
        }
    }

    private void SetFeedback(string message)
    {
        interactionFeedback = message;
        feedbackEndpoint = this;
        feedbackExpiry = Time.unscaledTime + FeedbackDuration;
        Debug.Log($"[{nameof(ConnectorEndpoint)}] {message}", this);
    }

    private void OnDestroy()
    {
        if (xrSelectEvent != null && xrSelectListener != null)
        {
            MethodInfo removeListenerMethod = xrSelectEvent.GetType().GetMethod("RemoveListener");
            removeListenerMethod?.Invoke(xrSelectEvent, new object[] { xrSelectListener });
        }

        if (selectedEndpoint == this)
            selectedEndpoint = null;
        if (feedbackEndpoint == this)
            feedbackEndpoint = null;
    }

    /// <summary>
    /// Validates mechanical keying, standard, gender, and availability.
    /// </summary>
    public bool CanConnectTo(ConnectorEndpoint target, out string reason)
    {
        if (target == null)
        {
            reason = "No target port detected.";
            return false;
        }
        if (IsConnected || target.IsConnected)
        {
            reason = "Port is already occupied.";
            return false;
        }
        if (gender == target.gender)
        {
            reason = $"Cannot mate {gender} to {target.gender}.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(connectorStandard) || string.IsNullOrWhiteSpace(keyingCode))
        {
            reason = $"Connector metadata is incomplete on '{name}'.";
            return false;
        }
        if (connectorStandard != target.connectorStandard)
        {
            reason = $"Incompatible connector: {connectorStandard} vs {target.connectorStandard}.";
            return false;
        }
        if (keyingCode != target.keyingCode)
        {
            reason = $"Keying mismatch! Port requires {target.keyingCode}, plug is {keyingCode}.";
            return false;
        }

        reason = "Valid connection.";
        return true;
    }

    /// <summary>
    /// Snaps a MalePlug flush onto a FemaleReceptacle and notifies the cable assembly.
    /// </summary>
    public bool TryConnectTo(ConnectorEndpoint target, out string feedback)
    {
        if (!CanConnectTo(target, out feedback))
        {
            Debug.LogWarning($"[Interconnect Rejected] {feedback}");
            return false;
        }

        ConnectorEndpoint plug = gender == PortGender.MalePlug ? this : target;
        ConnectorEndpoint port = gender == PortGender.FemaleReceptacle ? this : target;

        if (plug.movablePlugRoot == null)
        {
            feedback = $"'{plug.name}' has no movable plug root assigned.";
            Debug.LogWarning($"[{nameof(ConnectorEndpoint)}] {feedback}", plug);
            return false;
        }

        Quaternion targetSocketRot = Quaternion.LookRotation(-port.transform.forward, port.transform.up);
        Quaternion rotOffset = targetSocketRot * Quaternion.Inverse(plug.transform.rotation);
        plug.movablePlugRoot.rotation = rotOffset * plug.movablePlugRoot.rotation;

        Vector3 posOffset = port.transform.position - plug.transform.position;
        plug.movablePlugRoot.position += posOffset;
        plug.movablePlugRoot.SetParent(port.transform, true);

        plug.connectedEndpoint = port;
        port.connectedEndpoint = plug;

        plug.onConnected?.Invoke(port);
        port.onConnected?.Invoke(plug);

        if (plug.parentCable != null)
            plug.parentCable.EvaluateCircuitState();

        Debug.Log($"[Interconnect Success] {plug.signalMedium} mated to {port.name}");
        return true;
    }

    public void Disconnect()
    {
        if (!IsConnected) return;

        ConnectorEndpoint other = connectedEndpoint;
        ConnectorEndpoint plug = gender == PortGender.MalePlug ? this : other;
        connectedEndpoint = null;
        other.connectedEndpoint = null;

        if (plug.movablePlugRoot != null)
        {
            plug.movablePlugRoot.SetParent(plug.originalPlugParent, false);
            plug.movablePlugRoot.localPosition = plug.originalPlugLocalPosition;
            plug.movablePlugRoot.localRotation = plug.originalPlugLocalRotation;
            plug.movablePlugRoot.localScale = plug.originalPlugLocalScale;
        }

        onDisconnected?.Invoke();
        other.onDisconnected?.Invoke();

        if (plug.parentCable != null)
            plug.parentCable.EvaluateCircuitState();
    }
}