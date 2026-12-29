using System.Collections.Generic;
using System.Threading.Tasks;
using Model.Topology;

namespace ClientServices.Interfaces;

/// <summary>The network topology map as the desktop reads and edits it (S83, M112).</summary>
public interface INetworkTopologyService
{
    Task<TopologyGraph> GetGraphAsync();

    Task<List<NetworkLocationDto>> GetLocationsAsync();

    Task<List<NetworkSegmentDto>> GetSegmentsAsync();

    Task<NetworkLocationDto> CreateLocationAsync(NetworkLocationRequest request);

    Task<NetworkLocationDto> UpdateLocationAsync(int id, NetworkLocationRequest request);

    Task DeleteLocationAsync(int id);

    Task<NetworkSegmentDto> CreateSegmentAsync(NetworkSegmentRequest request);

    Task<NetworkSegmentDto> UpdateSegmentAsync(int id, NetworkSegmentRequest request);

    Task DeleteSegmentAsync(int id);

    Task<List<NetworkLinkDto>> GetLinksAsync();

    Task<NetworkLinkDto> CreateLinkAsync(NetworkLinkRequest request);

    Task DeleteLinkAsync(int id);

    /// <summary>How many hosts in the user's scope a CIDR would hold; a text that is not a network address is refused.</summary>
    Task<int> CountHostsInAsync(string cidr);
}
