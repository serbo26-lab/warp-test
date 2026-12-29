using System.Text;

namespace Tester;

public sealed partial class Study
{
    public static string Category(string group)=>group switch{
        "comparison"=>"Сравнение","positions"=>"Поля I","sizes"=>"Размеры","combos"=>"Сочетания J",
        "interval"=>"Интервалы, с","recovery"=>"Обрыв","warmup"=>"Прогрев","custom"=>"Свой набор",
        _=>group.ToUpperInvariant()
    };

    static string StageName(string stage)=>stage switch{
        "connect"=>"Старт","youtube204"=>"YouTube","download"=>"Загрузка 1 МБ",
        "after-idle"=>"После простоя","after-rebind"=>"После обрыва","confirm"=>"Подтверждение",_=>stage
    };

    static string Plain(string text)
    {
        if(string.IsNullOrWhiteSpace(text))return "—";
        var line=new StringBuilder();
        foreach(char c in text){
            if(char.IsControl(c)||c is '\u2028' or '\u2029'){line.Append(' ');continue;}
            if("\\|[]!<>*_~#\u0060&".Contains(c))line.Append('\\');
            line.Append(c);
        }
        return line.ToString();
    }

    public string Markdown()
    {
        var md=new StringBuilder();
        void Line(string text="")=>md.AppendLine(text);
        var all=Results.Where(Counted).ToArray();
        var times=all.Where(r=>r.Ok).Select(r=>r.TimeMs!.Value).Order().ToArray();
        var scores=Scores();
        string mode=Mode switch{0=>"Быстрый",1=>"Стандартный",2=>"Полный",3=>"Выборочный",_=>"—"};
        string Rate(int n,int total)=>total==0?"—":$"{100.0*n/total:F1}%";
        int n=times.Length;
        Line("# Original Network Tester");
        Line();
        Line($"**{mode}** · {(Complete?"Серия завершена":"Промежуточный результат")} · {Results.Count} из {Plan.Count} шагов");
        Line();
        Line($"- Начало серии — {Created.UtcDateTime:dd.MM.yyyy HH:mm:ss} UTC");
        Line($"- Провайдер — {Plain(Participant.Provider)}");
        Line($"- Город — {Plain(Participant.City)}");
        Line($"- Сеть — {Plain(Participant.Network)}");
        Line($"- Порт UDP — {UdpPort}, тайм-аут — {Timeout} с");
        Line($"- Версия — {Plain(Version)}, ядро — {Plain(Core)}, Windows — {Plain(Windows)}");
        Line($"- Серия — {Id}");
        Line();
        Line("## Итоги");
        Line();
        Line($"- Успешные подключения — {n} из {all.Length} ({Rate(n,all.Length)})");
        Line($"- Быстрее 1 секунды — {times.Count(t=>t<1000)}");
        Line($"- Тайм-ауты первого запроса — {all.Count(m=>m.Samples[0].Reason=="timeout")}");
        if(n>0)Line($"- Медиана успешных подключений — {(times[(n-1)/2]+times[n/2]+1)/2} мс");
        if(Results.Count!=all.Length)Line($"- Исключено из подсчёта — {Results.Count-all.Length} (прогрев и конфликты параметров)");
        Line();
        Line("В зачёт идёт первый запрос каждой попытки. Дополнительные запросы перечислены в журнале.");
        if(Mode==3){
            var p=Plan[0].Profile;
            Line();
            Line("## Параметры");
            Line();
            Line($"- Jc / Jmin / Jmax — {p.Jc} / {p.Jmin} / {p.Jmax}");
            Line($"- S1–S4 — {string.Join(", ",p.S)}");
            Line($"- H1–H4 — {Plain(string.Join(", ",p.H))}");
            Line($"- MTU — {p.Mtu}, Keepalive — {p.Keepalive} с, версия — {p.Version}");
            Line($"- Пауза — {Plan[0].Pause} с, проверка после простоя — {(Plan[0].Recovery?"да":"нет")}");
        }
        foreach(var group in scores.GroupBy(s=>s.Group).OrderBy(g=>Results.FindIndex(m=>m.Test.Group==g.Key))){
            Line();
            Line($"## {Plain(Category(group.Key))}");
            Line();
            if(group.Key=="comparison"){
                Line("Числа после буквы варианта обозначают Jc / Jmin / Jmax. В B и C добавлены четыре разных пакета по 8 байт.");
                Line();
            }
            Line("| Вариант | Успехи | Доля | Быстрее 1 с | Медиана, мс |");
            Line("|:---|---:|---:|---:|---:|");
            foreach(var s in group)
                Line($"| {Plain(Description(s.Code))} | {s.Successful}/{s.Attempts} | {Rate(s.Successful,s.Attempts)} | {s.Fast} | {s.MedianMs?.ToString()??"—"} |");
        }
        Line();
        Line("## Журнал запросов");
        Line();
        Line("| № | Время UTC | Группа | Вариант | Этап | Результат | мс | HTTP | Байт |");
        Line("|---:|:---|:---|:---|:---|:---|---:|---:|---:|");
        foreach(var m in Results){
            foreach(var r in m.Samples){
                string result=r.Success?"Успех":r.Reason switch{
                    "timeout"=>"Тайм-аут","invalid-settings"=>"Конфликт настроек",
                    "unexpected-response"=>"Неожиданный ответ","http-error"=>"Ошибка HTTP",_=>Plain(r.Reason)};
                Line($"| {m.Number} | {r.Start.UtcDateTime:HH:mm:ss.fff} | {Plain(Category(m.Test.Group))} | {Plain(m.Test.Code)} | {Plain(StageName(r.Stage))} | {result} | {r.ElapsedMs} | {(r.Status==0?"—":r.Status.ToString())} | {r.Bytes} |");
            }
        }
        return md.ToString();
    }
}
