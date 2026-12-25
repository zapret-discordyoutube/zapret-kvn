using System.Collections.ObjectModel;
using Kvn.Services.Reports;
namespace Kvn.Core;

/// One thing the person can choose on the complaint page.
public sealed class ComplaintChoice : Obs
{
    public string Code { get; init; } = ""; public string Word { get; init; } = ""; public Cmd Cmd { get; init; } = null!;
    /// More is asked after this one: the arrow at its end.
    public bool HasMore { get; init; }
}

/// The page of one line of our service (owner 2026-12-25): what the service says about it, when that was checked, and «Сообщить о проблеме»: the reason is one click. `send` returns the id of the complaint, whose way comes to `Moved`.
public sealed class ComplaintVM : Obs, IClosable
{
    readonly Func<string, string, string, string?> _send; string? _id; string _parent = "", _title = "", _text = "", _kind = "none", _words = ""; bool _sent, _typing;
    public ComplaintVM(ServerItem server, Func<string, string, string, string?> send, Action support)
    {
        Server = server; _send = send; SupportCmd = new Cmd(support); BackCmd = new Cmd(ShowReasons); SendCmd = new Cmd(() => Send(ComplaintRecord.ResourceProblem, ComplaintRecord.OtherResource, _words)); ShowReasons();
    }
    public Action? RequestClose { get; set; }
    public ServerItem Server { get; }
    public ObservableCollection<ComplaintChoice> Choices { get; } = new();
    public Cmd SupportCmd { get; } public Cmd BackCmd { get; } public Cmd SendCmd { get; }
    public string Question => _parent.Length > 0 ? "Что именно не работает?" : "Что не так с этим сервером?";
    public bool Asking => !_sent; public bool Sent { get => _sent; private set { if (Set(ref _sent, value)) Raise(nameof(Asking), nameof(Typing), nameof(CanGoBack)); } }
    public bool CanGoBack => !_sent && _parent.Length > 0;
    public bool Typing => !_sent && _typing;
    public string Words { get => _words; set => Set(ref _words, value.Length > ComplaintRecord.MaxWords ? value[..ComplaintRecord.MaxWords] : value); }
    public string AnswerTitle { get => _title; private set => Set(ref _title, value); } public string AnswerText { get => _text; private set { if (Set(ref _text, value)) Raise(nameof(HasAnswerText)); } } public bool HasAnswerText => _text.Length > 0;
    public string AnswerKind { get => _kind; private set => Set(ref _kind, value); }

    void ShowReasons()
    {
        _parent = ""; _typing = false; Fill(ComplaintRecord.Problems.Select(p => new ComplaintChoice { Code = p.Code, Word = p.Word, HasMore = p.Code == ComplaintRecord.ResourceProblem, Cmd = new Cmd(() => { if (p.Code == ComplaintRecord.ResourceProblem) ShowResources(); else Send(p.Code, "", ""); }) }));
    }
    void ShowResources()
    {
        _parent = ComplaintRecord.ResourceProblem;
        Fill(ComplaintRecord.Resources.Select(r => new ComplaintChoice { Code = r.Code, Word = r.Word, HasMore = r.Code == ComplaintRecord.OtherResource, Cmd = new Cmd(() => { if (r.Code == ComplaintRecord.OtherResource) { _typing = true; Raise(nameof(Typing)); } else Send(_parent, r.Code, ""); }) }));
    }
    void Fill(IEnumerable<ComplaintChoice> choices) { var all = choices.ToList(); Choices.Clear(); foreach (var c in all) Choices.Add(c); Raise(nameof(Question), nameof(CanGoBack), nameof(Typing)); }

    void Send(string problem, string resource, string words) { if (_sent) return; Sent = true; Show(ComplaintState.Sending); _id = _send(problem, resource, words); if (_id is null) Show(ComplaintState.Refused); }

    /// A complaint moved on (window thread); one of another page is not ours.
    public void Moved(string id, ComplaintState state) { if (_sent && _id == id) Show(state); }

    void Show(ComplaintState state)
    {
        (AnswerTitle, AnswerText, AnswerKind) = state switch
        {
            ComplaintState.Sending => ("Отправляем…", "", "none"),
            ComplaintState.Accepted => ("Жалоба принята", Server.Service is { Marks.Count: > 0 } s ? "Мы уже знаем: " + s.Marks[0].Known() : "Сбоев на этом сервере пока не видим, проверим", "good"),
            ComplaintState.Waiting => ("Отправим, когда появится связь", "Жалоба сохранена на этом компьютере", "mid"),
            _ => ("Отправить не получилось", "Напишите об этом в поддержку", "bad"),
        };
    }
}
