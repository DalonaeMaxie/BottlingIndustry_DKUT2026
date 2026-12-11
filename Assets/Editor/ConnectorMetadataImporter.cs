using UnityEditor;
using UnityEngine;

public class ConnectorMetadataImporter : AssetPostprocessor
{
    void OnPostprocessGameObjectWithUserProperties(GameObject go, string[] propNames, object[] values)
    {
        bool isConnectorSocket = false;
        for (int i = 0; i < propNames.Length; i++)
        {
            if (propNames[i] == "ConnectorStandard")
            {
                isConnectorSocket = true;
                break;
            }
        }

        if (!isConnectorSocket) return;

        ConnectorEndpoint endpoint = go.GetComponent<ConnectorEndpoint>();
        if (endpoint == null)
            endpoint = go.AddComponent<ConnectorEndpoint>();

        for (int i = 0; i < propNames.Length; i++)
        {
            string key = propNames[i];
            object val = values[i];

            switch (key)
            {
                case "ConnectorStandard":
                    endpoint.connectorStandard = val.ToString();
                    break;
                case "KeyingCode":
                    endpoint.keyingCode = val.ToString();
                    break;
                case "SignalMedium":
                    endpoint.signalMedium = val.ToString();
                    break;
                case "Gender":
                    endpoint.gender = val.ToString() == "Male_Plug"
                        ? ConnectorEndpoint.PortGender.MalePlug
                        : ConnectorEndpoint.PortGender.FemaleReceptacle;
                    break;
                case "OuterDiameter_mm":
                    if (float.TryParse(val.ToString(), out float dia))
                        endpoint.outerDiameterMm = dia;
                    break;
            }
        }

        EditorUtility.SetDirty(go);
    }
}