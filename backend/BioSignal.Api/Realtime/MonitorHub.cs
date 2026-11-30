using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace BioSignal.Api.Realtime;

/// <summary>
/// SignalR merkezi. Tüm istemciler genel bakış akışını (yaşamsal değerler, 125 Hz EKG, metrikler,
/// uyarılar) alır. Bir hastanın detay ekranını açan istemci <c>patient-{id}</c> grubuna katılır ve
/// o hastanın tam çözünürlüklü (250 Hz) EKG akışını alır.
/// </summary>
public sealed class MonitorHub : Hub
{
    private readonly WatchRegistry _watch;

    public MonitorHub(WatchRegistry watch) => _watch = watch;

    public static string PatientGroup(int id) => $"patient-{id}";

    public async Task WatchPatient(int patientId)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, PatientGroup(patientId));
        _watch.Add(Context.ConnectionId, patientId);
    }

    public async Task UnwatchPatient(int patientId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, PatientGroup(patientId));
        _watch.Remove(Context.ConnectionId, patientId);
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        _watch.RemoveConnection(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>
/// Hangi hastanın detay akışını izleyen bağlantı olduğunu tutar. SignalR grup üyeliğini
/// sorgulamaya izin vermez; izleyicisi olmayan hasta için 250 Hz veriyi serileştirmemek
/// (CPU ve bant genişliği tasarrufu) için bu kayıt gerekir.
/// </summary>
public sealed class WatchRegistry
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, byte>> _byConnection = new();

    public void Add(string connectionId, int patientId) =>
        _byConnection.GetOrAdd(connectionId, _ => new ConcurrentDictionary<int, byte>())[patientId] = 0;

    public void Remove(string connectionId, int patientId)
    {
        if (_byConnection.TryGetValue(connectionId, out var set)) set.TryRemove(patientId, out _);
    }

    public void RemoveConnection(string connectionId) => _byConnection.TryRemove(connectionId, out _);

    public HashSet<int> WatchedPatients()
    {
        var result = new HashSet<int>();
        foreach (var set in _byConnection.Values)
            foreach (var id in set.Keys) result.Add(id);
        return result;
    }

    public int ConnectionCount => _byConnection.Count;
}
