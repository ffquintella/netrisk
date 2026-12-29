using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Exceptions;
using Model.Topology;
using RestSharp;

namespace ClientServices.Services;

/// <summary>
/// The network topology map over REST (S83, M112). Every call reads the server's refusal (<c>reportErrorResponses</c>), so a
/// 400 from a bad CIDR or a 409 from a duplicate reaches the editor as itself rather than as a transport failure. Writes use
/// the client without retry: a repeated create would be a second row.
/// </summary>
public class NetworkTopologyRestService(IRestService restService) : RestServiceBase(restService), INetworkTopologyService
{
    private const string Root = "/NetworkTopology";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public Task<TopologyGraph> GetGraphAsync() => ReadAsync<TopologyGraph>($"{Root}/Graph", "Error reading the network topology");

    public Task<List<NetworkLocationDto>> GetLocationsAsync() =>
        ReadAsync<List<NetworkLocationDto>>($"{Root}/Locations", "Error listing the network locations");

    public Task<List<NetworkSegmentDto>> GetSegmentsAsync() =>
        ReadAsync<List<NetworkSegmentDto>>($"{Root}/Segments", "Error listing the network segments");

    public Task<NetworkLocationDto> CreateLocationAsync(NetworkLocationRequest request) =>
        WriteAsync<NetworkLocationDto>(Method.Post, $"{Root}/Locations", request, "Error creating the network location");

    public Task<NetworkLocationDto> UpdateLocationAsync(int id, NetworkLocationRequest request) =>
        WriteAsync<NetworkLocationDto>(Method.Put, $"{Root}/Locations/{id}", request, "Error changing the network location");

    public Task DeleteLocationAsync(int id) =>
        WriteAsync<object>(Method.Delete, $"{Root}/Locations/{id}", null, "Error deleting the network location");

    public Task<NetworkSegmentDto> CreateSegmentAsync(NetworkSegmentRequest request) =>
        WriteAsync<NetworkSegmentDto>(Method.Post, $"{Root}/Segments", request, "Error creating the network segment");

    public Task<NetworkSegmentDto> UpdateSegmentAsync(int id, NetworkSegmentRequest request) =>
        WriteAsync<NetworkSegmentDto>(Method.Put, $"{Root}/Segments/{id}", request, "Error changing the network segment");

    public Task DeleteSegmentAsync(int id) =>
        WriteAsync<object>(Method.Delete, $"{Root}/Segments/{id}", null, "Error deleting the network segment");

    public Task<List<NetworkLinkDto>> GetLinksAsync() =>
        ReadAsync<List<NetworkLinkDto>>($"{Root}/Links", "Error listing the network links");

    public Task<NetworkLinkDto> CreateLinkAsync(NetworkLinkRequest request) =>
        WriteAsync<NetworkLinkDto>(Method.Post, $"{Root}/Links", request, "Error linking the network segments");

    public Task DeleteLinkAsync(int id) =>
        WriteAsync<object>(Method.Delete, $"{Root}/Links/{id}", null, "Error deleting the network link");

    public async Task<int> CountHostsInAsync(string cidr)
    {
        ArgumentNullException.ThrowIfNull(cidr);

        using var client = RestService.GetReliableClient(reportErrorResponses: true);
        var request = new RestRequest($"{Root}/Segments/Match");
        request.AddQueryParameter("cidr", cidr);

        var response = await client.ExecuteAsync(request, Method.Get);
        ThrowIfRefused(response, $"{Root}/Segments/Match", "GET", "Error counting the hosts in the network");
        return int.TryParse(response.Content, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? count
            : throw new InvalidHttpRequestException("The server answered with an unreadable body.", $"{Root}/Segments/Match", "GET");
    }

    private async Task<T> ReadAsync<T>(string route, string failure)
    {
        using var client = RestService.GetReliableClient(reportErrorResponses: true);
        var response = await client.ExecuteAsync(new RestRequest(route), Method.Get);
        ThrowIfRefused(response, route, "GET", failure);
        return Deserialize<T>(response, route, "GET");
    }

    private async Task<T> WriteAsync<T>(Method method, string route, object? body, string failure)
    {
        using var client = MutatingClient(reportErrorResponses: true);
        var request = new RestRequest(route);
        if (body is not null) request.AddJsonBody(body);

        var response = await client.ExecuteAsync(request, method);
        ThrowIfRefused(response, route, method.ToString().ToUpperInvariant(), failure);

        // A delete answers 204 with no body: nothing to read.
        return method == Method.Delete ? default! : Deserialize<T>(response, route, method.ToString().ToUpperInvariant());
    }

    private T Deserialize<T>(RestResponse response, string route, string method)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(response.Content) && JsonSerializer.Deserialize<T>(response.Content, JsonOptions) is { } value)
                return value;
        }
        catch (JsonException ex)
        {
            Logger.Error("Unreadable answer from {Method} {Route}: {Message}", method, route, ex.Message);
        }

        throw new InvalidHttpRequestException("The server answered with an unreadable body.", route, method);
    }
}
