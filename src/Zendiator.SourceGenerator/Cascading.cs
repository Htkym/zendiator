using System.Linq;

namespace Zendiator.SourceGenerator;

internal sealed partial class Fusion
{
    private void ValidateCascades()
    {
        foreach (var route in _routes.Where(r => r.Handlers.Any(h => h.Cascade != null)))
        {
            if (route.Publish || route.Family == Family.Stream)
            {
                Reject("Cascaded results require a request handler.");
                continue;
            }
            foreach (var follow in route.Handlers.Where(h => h.Cascade != null).SelectMany(h => h.Cascade!.Messages))
            {
                var type = follow.Message.Type;
                var supported = follow.Delivery switch
                {
                    Delivery.Outbox => route.Async,
                    Delivery.Notification => HasRoute(route.Async ? Family.PublishAsync : Family.Publish),
                    Delivery.SyncRequest => HasRoute(Family.Send),
                    Delivery.Request => route.Async && HasRoute(Family.SendAsync),
                    _ => composition.PubSub
                };
                if (!supported)
                    Reject($"No compatible {follow.Delivery} delivery for {type} from {route.Request.Type}.");
                bool HasRoute(Family family) => _routes.Any(r => r.Family == family && r.Request.Type == type && !r.Request.Multi);
            }
        }
    }

    private void CaptureCascade(Route route, string expression, bool shared)
    {
        var call = route.Async ? $"await {expression}.ConfigureAwait(false)" : expression;
        _body.AppendLine((shared ? "var " : "") + "completed = " + call + ";");
        var outbox = route.Cascade!.Messages.Where(m => m.Delivery == Delivery.Outbox).ToArray();
        if (outbox.Length != 0)
        {
            _requiresScope = true;
            _body.AppendLine("if (_sp.GetService<IOutboxSink>() is { } sink) {");
            foreach (var message in outbox)
                _body.AppendLine($"if (completed.{message.Member} is {{ }} queued{message.Member}) await sink.EnqueueAsync(queued{message.Member}, token).ConfigureAwait(false);");
            _body.AppendLine("}");
        }
        if (shared)
            _body.AppendLine("cascade.Value = completed;");
        _body.AppendLine("result = completed.Response;");
    }

    private void DeliverCascade(Route route, bool shared)
    {
        if (shared)
            _body.AppendLine("if (cascade.Value is { } completed) {");
        foreach (var message in route.Cascade!.Messages)
        {
            if (message.Delivery == Delivery.Outbox)
                continue;
            var value = "next" + message.Member;
            var type = message.Message.Type;
            var send = message.Delivery switch
            {
                Delivery.Notification => route.Async ? $"await PublishAsync({value}, token).ConfigureAwait(false)" : $"Publish(in {value}, token)",
                Delivery.SyncRequest => $"Send(in {value}, token)",
                Delivery.Request => $"await SendAsync({value}, token).ConfigureAwait(false)",
                _ => route.Async ? $"await _sp.GetRequiredService<global::Zendiator.PubSub.IPublisher<{type}>>().PublishAsync({value}, token).ConfigureAwait(false)"
                    : $"_sp.GetRequiredService<global::Zendiator.PubSub.ISyncPublisher<{type}>>().Publish(in {value}, token)"
            };
            _body.AppendLine($"if (completed.{message.Member} is {{ }} {value}) {send};");
        }
        if (shared)
            _body.AppendLine("}");
    }
}
