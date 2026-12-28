// Регрессионный стенд: гонка TryReLoadTabs (рабочий поток экранеров + MCP) -> задвоенные вкладки.
// Это модель потока управления, не сам BotTabScreener. Ожидание: locked=False даёт дубли (tabs > unique), locked=True: tabs == unique == 82.
// Запуск: dotnet run --project tools/screener-race-check ; код возврата 1, если с замком есть дубли.
foreach (var locked in new[]{false,true}) {
  var s=new S(); for(int i=0;i<82;i++) s.Names.Add("SEC"+i); s.Need=true;
  var w=new Thread(()=>{ for(int k=0;k<40;k++){ Thread.Sleep(50); try{ s.Reload(locked);}catch{} } });
  w.Start(); Thread.Sleep(120); try{ s.Reload(locked);}catch{} w.Join();
  Console.WriteLine($"locked={locked}: tabs={s.Tabs.Count} unique={s.Tabs.Distinct().Count()}");
  if (locked && s.Tabs.Count != s.Tabs.Distinct().Count()) Environment.ExitCode = 1;
}
// Replica of the TryReLoadTabs / TryCreateTab control flow (check-then-add, flag reset at end)
class S {
  public List<string> Tabs = new(); public List<string> Names = new(); public bool Need; object L = new();
  void Create(string n){ if(Tabs.Contains(n)) return; Thread.Sleep(5); Tabs.Add(n); } // 5ms = tab construction
  void Body(){ if(!Need) return; foreach(var n in Names) Create(n); Need=false; }
  public void Reload(bool locked){ if(locked) lock(L) Body(); else Body(); }
}
