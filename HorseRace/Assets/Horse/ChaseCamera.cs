using UnityEngine;

public class ChaseCamera : MonoBehaviour
{
    static readonly Vector3 k_Offset = new Vector3(24f, 7f, 12f);

    HorseBody[] m_Horses;

    void Start()
    {
        m_Horses = FindObjectsByType<HorseBody>(FindObjectsSortMode.None);
    }

    void LateUpdate()
    {
        var pack = Vector3.zero;
        foreach (var horse in m_Horses)
        {
            pack += horse.Trunk.transform.position;
        }
        pack /= m_Horses.Length;
        transform.position = pack + k_Offset;
        transform.LookAt(pack);
    }
}
