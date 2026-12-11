using UnityEngine;
using UnityEngine.Events;

[RequireComponent(typeof(LineRenderer))]
public class DynamicCableAssembly : MonoBehaviour
{
    [Header("Assembly References")]
    public GameObject coiledStorageMesh;
    public ConnectorEndpoint socketA;
    public ConnectorEndpoint socketB;
    public Material cableMaterial;

    [Header("Cable Physics Visuals")]
    [Range(0.05f, 0.8f)]
    public float sagFactor = 0.25f;
    public int curveSegments = 24;

    [Header("Simulation Output (Fires when BOTH ends are plugged in)")]
    public UnityEvent<string> onCircuitCompleted;
    public UnityEvent<string> onCircuitBroken;

    private LineRenderer lineRenderer;
    private bool isDeployedFromRack = false;
    private bool isCircuitActive = false;

    void Awake()
    {
        lineRenderer = GetComponent<LineRenderer>();
        lineRenderer.positionCount = Mathf.Max(2, curveSegments);
        lineRenderer.numCapVertices = 8;
        lineRenderer.numCornerVertices = 4;
        lineRenderer.useWorldSpace = true;

        if (cableMaterial != null)
            lineRenderer.material = cableMaterial;

        float widthMeters = (socketA != null ? socketA.outerDiameterMm : 8f) / 1000f;
        lineRenderer.startWidth = widthMeters;
        lineRenderer.endWidth = widthMeters;
        lineRenderer.enabled = false;

        if (socketA != null) socketA.parentCable = this;
        if (socketB != null) socketB.parentCable = this;
    }

    /// <summary>
    /// Call when either plug is picked up in VR or Desktop mode.
    /// </summary>
    public void DeployFromRack()
    {
        if (isDeployedFromRack) return;
        isDeployedFromRack = true;

        if (coiledStorageMesh != null)
            coiledStorageMesh.SetActive(false);

        lineRenderer.enabled = true;
    }

    /// <summary>
    /// Resets the cable back into its coiled state on the storage rack.
    /// </summary>
    public void ReturnToRack(Vector3 plugALocalPos, Quaternion plugALocalRot, Vector3 plugBLocalPos, Quaternion plugBLocalRot)
    {
        if (socketA != null) socketA.Disconnect();
        if (socketB != null) socketB.Disconnect();

        isDeployedFromRack = false;
        lineRenderer.enabled = false;

        if (coiledStorageMesh != null)
            coiledStorageMesh.SetActive(true);

        if (socketA?.movablePlugRoot != null)
        {
            socketA.movablePlugRoot.SetParent(transform);
            socketA.movablePlugRoot.localPosition = plugALocalPos;
            socketA.movablePlugRoot.localRotation = plugALocalRot;
        }
        if (socketB?.movablePlugRoot != null)
        {
            socketB.movablePlugRoot.SetParent(transform);
            socketB.movablePlugRoot.localPosition = plugBLocalPos;
            socketB.movablePlugRoot.localRotation = plugBLocalRot;
        }
    }

    void LateUpdate()
    {
        if (!isDeployedFromRack || socketA == null || socketB == null) return;
        DrawCatenaryCurve(socketA.transform.position, socketB.transform.position);
    }

    private void DrawCatenaryCurve(Vector3 p0, Vector3 p2)
    {
        float dist = Vector3.Distance(p0, p2);
        Vector3 midPoint = (p0 + p2) * 0.5f;
        midPoint.y -= dist * sagFactor; // Gravity sag proportional to span

        for (int i = 0; i < curveSegments; i++)
        {
            float t = i / (float)(curveSegments - 1);
            // Quadratic Bezier interpolation
            Vector3 pos = Mathf.Pow(1 - t, 2) * p0 +
                          2 * (1 - t) * t * midPoint +
                          Mathf.Pow(t, 2) * p2;
            lineRenderer.SetPosition(i, pos);
        }
    }

    public void EvaluateCircuitState()
    {
        bool bothConnected = socketA != null && socketB != null && socketA.IsConnected && socketB.IsConnected;

        if (bothConnected && !isCircuitActive)
        {
            isCircuitActive = true;
            onCircuitCompleted?.Invoke(socketA.signalMedium);
        }
        else if (!bothConnected && isCircuitActive)
        {
            isCircuitActive = false;
            string medium = socketA != null ? socketA.signalMedium : socketB.signalMedium;
            onCircuitBroken?.Invoke(medium);
        }
    }
}