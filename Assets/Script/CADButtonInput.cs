using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using realvirtual;

[RequireComponent(typeof(Collider))]
public class CADButtonInput : MonoBehaviour
{
    [Header("PLC Input Signal (%I)")]
    public PLCInputBool stateSignal;

    [Header("Button Behavior")]
    public bool toggle = false;
    public bool activeOnStart = false;
    public float pulseDuration = 0.5f;

    private bool _currentState;
    private float _releaseTime;
    private XRSimpleInteractable _xrInteractable;

    private void Awake()
    {
        _xrInteractable = GetComponent<XRSimpleInteractable>();
        if (_xrInteractable == null)
            _xrInteractable = gameObject.AddComponent<XRSimpleInteractable>();

        _xrInteractable.selectEntered.AddListener(OnXRSelectEntered);
    }

    private void Start()
    {
        _currentState = activeOnStart;
        SetState(_currentState);

        if (stateSignal == null)
            Debug.LogError($"[{nameof(CADButtonInput)}] No PLC input signal is assigned to '{name}'.", this);
    }

    private void Update()
    {
        if (!toggle && _currentState && Time.unscaledTime >= _releaseTime)
            SetState(false);
    }

    private void OnMouseDown()
    {
        Press();
    }

    public void Press()
    {
        if (toggle)
        {
            SetState(!_currentState);
        }
        else
        {
            SetState(true);
            _releaseTime = Time.unscaledTime + Mathf.Max(0f, pulseDuration);
        }
    }

    private void OnXRSelectEntered(SelectEnterEventArgs args)
    {
        Press();
    }

    private void SetState(bool value)
    {
        _currentState = value;
        if (stateSignal != null)
            stateSignal.SetValue(value);
    }

    private void OnDisable()
    {
        if (!toggle && _currentState)
            SetState(false);
    }

    private void OnDestroy()
    {
        if (_xrInteractable != null)
            _xrInteractable.selectEntered.RemoveListener(OnXRSelectEntered);
    }
}
