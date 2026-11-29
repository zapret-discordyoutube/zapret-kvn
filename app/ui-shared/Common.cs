namespace Kvn.Ui;
public interface IPage { void Attach(Kvn.Core.MainVM vm); bool OwnEntrance => false; /** the page draws its own title and fills the whole area: the tab host hides its heading and margins */ bool FullBleed => false; }
