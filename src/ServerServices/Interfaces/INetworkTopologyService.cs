using Model.Topology;

namespace ServerServices.Interfaces;

/// <summary>
/// The network topology map (S83, M112): the locations and subnets a user declares, and the graph the map draws from them and
/// from the hosts. Everything is read and written through the caller's entity scope; a location or subnet with no entity
/// belongs to the organization, which every reader sees and a scoped caller cannot write.
/// </summary>
public interface INetworkTopologyService
{
    /// <summary>The graph for the caller: hosts placed by address, the boxes they sit in, and the worst severity of each.</summary>
    Task<TopologyGraph> GetGraphAsync(CancellationToken ct = default);

    Task<List<NetworkLocationDto>> GetLocationsAsync(CancellationToken ct = default);

    Task<List<NetworkSegmentDto>> GetSegmentsAsync(CancellationToken ct = default);

    /// <exception cref="Model.Exceptions.InvalidParameterException">A missing or over-long name, or a parent that is missing or would make a cycle.</exception>
    Task<NetworkLocationDto> CreateLocationAsync(NetworkLocationRequest request, CancellationToken ct = default);

    /// <exception cref="Model.Exceptions.DataNotFoundException">No such location in the caller's scope.</exception>
    /// <exception cref="Model.Exceptions.InvalidParameterException">As for create.</exception>
    Task<NetworkLocationDto> UpdateLocationAsync(int id, NetworkLocationRequest request, CancellationToken ct = default);

    /// <exception cref="Model.Exceptions.DataNotFoundException">No such location in the caller's scope.</exception>
    /// <exception cref="Model.Exceptions.InvalidParameterException">Another location sits inside it.</exception>
    Task DeleteLocationAsync(int id, CancellationToken ct = default);

    /// <exception cref="Model.Exceptions.InvalidParameterException">A missing name, a CIDR that is not a network address, an unknown location or parent, or a parent that does not hold the subnet.</exception>
    /// <exception cref="Model.Exceptions.DataAlreadyExistsException">The same network is already declared for this entity.</exception>
    Task<NetworkSegmentDto> CreateSegmentAsync(NetworkSegmentRequest request, CancellationToken ct = default);

    /// <exception cref="Model.Exceptions.DataNotFoundException">No such subnet in the caller's scope.</exception>
    Task<NetworkSegmentDto> UpdateSegmentAsync(int id, NetworkSegmentRequest request, CancellationToken ct = default);

    /// <exception cref="Model.Exceptions.DataNotFoundException">No such subnet in the caller's scope.</exception>
    /// <exception cref="Model.Exceptions.InvalidParameterException">Another subnet is declared inside it.</exception>
    Task DeleteSegmentAsync(int id, CancellationToken ct = default);

    Task<List<NetworkLinkDto>> GetLinksAsync(CancellationToken ct = default);

    /// <exception cref="Model.Exceptions.InvalidParameterException">The same subnet at both ends, or a subnet that does not exist in the caller's scope.</exception>
    /// <exception cref="Model.Exceptions.DataAlreadyExistsException">The two subnets are already linked, in either direction.</exception>
    Task<NetworkLinkDto> CreateLinkAsync(NetworkLinkRequest request, CancellationToken ct = default);

    /// <exception cref="Model.Exceptions.DataNotFoundException">No such link in the caller's scope.</exception>
    Task DeleteLinkAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// How many hosts a CIDR would hold in the caller's scope, for the editor's "N hosts matched". The text may be loose;
    /// a text that is not a network address is an <see cref="Model.Exceptions.InvalidParameterException"/>.
    /// </summary>
    Task<int> CountHostsInAsync(string cidr, CancellationToken ct = default);
}
