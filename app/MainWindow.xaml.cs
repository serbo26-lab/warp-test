using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Tester;

namespace OriginalNetworkTester;

public partial class MainWindow : Window
{
    readonly Dictionary<string,Control> fields=[];
    CancellationTokenSource? active;
    Study? study;
    string? reportFolder;
    bool closing,ready;

    public MainWindow()
    {
        InitializeComponent();
        Field(GeneralFields,"rounds","Круги A–D / повторы", "12",215);
        Field(GeneralFields,"timeout","Тайм-аут, с","5",160);
        Field(GeneralFields,"pause","Пауза, с","0",160);
        foreach(var f in new[]{("Jc",6),("Jmin",10),("Jmax",50),("MTU",1280),("Keepalive",25),("Версия",3)})
            Field(CustomFields,f.Item1,f.Item1,f.Item2.ToString(),123);
        for(int i=1;i<=5;i++)Field(CustomFields,"I"+i,"I"+i,i==1?Settings.DefaultI1:"",262);
        for(int i=1;i<=4;i++)Field(CustomFields,"S"+i,"S"+i,"0",95);
        for(int i=1;i<=4;i++)Field(CustomFields,"H"+i,"H"+i,i.ToString(),95);
        for(int i=0;i<6;i++)Field(CustomFields,"T"+i,Settings.TimingNames[i],Plans.A.Timing[i],262);
        Field(CustomFields,"header","Header protection key (Base64)","",262,true);
        for(int i=1;i<=3;i++)Field(CustomFields,"J"+i,"J"+i,"",200);
        Field(CustomFields,"itime","Itime, с","0",125);
        void SetVersion(){
            bool v3=Value("Версия")=="3", v1=Value("Версия")=="1";
            Cookies.IsEnabled=Trailers.IsEnabled=fields["header"].IsEnabled=v3;
            for(int i=0;i<6;i++)fields["T"+i].IsEnabled=v3;
            foreach(var k in new[]{"J1","J2","J3","itime"})fields[k].IsEnabled=v1;
        }
        ((TextBox)fields["Версия"]).TextChanged+=(_,_)=>SetVersion();SetVersion();
        string[] labels=["Device ID","Access token","License key","Private Key *","IPv4 *","IPv6","Peer Public Key *","Reserved bytes *","Server Address *","Server Port *","Public Key"];
        for(int j=0;j<labels.Length;j++)Field(CredentialFields,"id"+j,labels[j],"",360,j<=3);
        Auto.Checked+=(_,_)=>RefreshAccount();
        Manual.Checked+=(_,_)=>RefreshAccount();
        foreach(string name in new[]{"rounds","timeout","pause"})((TextBox)fields[name]).TextChanged+=(_,_)=>EstimatePlan();
        Idle.Checked+=(_,_)=>EstimatePlan();Idle.Unchecked+=(_,_)=>EstimatePlan();
        Media.Checked+=(_,_)=>EstimatePlan();Media.Unchecked+=(_,_)=>EstimatePlan();
        ready=true;
        RefreshAccount();EstimatePlan();
        if (SystemParameters.WorkArea.Height < Height) Height=Math.Max(MinHeight,SystemParameters.WorkArea.Height-20);
        if (SystemParameters.WorkArea.Width < Width) Width=Math.Max(MinWidth,SystemParameters.WorkArea.Width-20);
    }

    void Field(Panel panel,string key,string title,string text,int width,bool secret=false)
    {
        var box=new StackPanel{Width=width,Margin=new(0,0,12,10)};
        var caption=new TextBlock{Text=title,FontSize=14,Margin=new(0,0,0,4)};
        Control input=secret?new PasswordBox{MaxLength=512}:new TextBox{Text=text,MaxLength=3000};
        System.Windows.Automation.AutomationProperties.SetName(input,title);
        box.Children.Add(caption);box.Children.Add(input);panel.Children.Add(box);fields[key]=input;
    }
    string Value(string key)=>(fields[key] is PasswordBox pw?pw.Password:((TextBox)fields[key]).Text).Trim();
    int Num(string key,int min=0,int max=65535)
    {
        if(!int.TryParse(Value(key),out var n)||n<min||n>max)throw new FormatException($"Поле {key}. Допустимые значения от {min} до {max}.");
        return n;
    }
    Settings Custom()=>new(){
        Jc=Num("Jc"),Jmin=Num("Jmin"),Jmax=Num("Jmax"),Mtu=Num("MTU"),Keepalive=Num("Keepalive"),Version=Num("Версия"),
        I=Enumerable.Range(1,5).Select(i=>Value("I"+i)).ToArray(),S=Enumerable.Range(1,4).Select(i=>Num("S"+i)).ToArray(),
        H=Enumerable.Range(1,4).Select(i=>Value("H"+i)).ToArray(),
        Timing=Value("Версия")=="3"?Enumerable.Range(0,6).Select(i=>Value("T"+i)).ToArray():Plans.A.Timing,
        J=Value("Версия")=="1"?[Value("J1"),Value("J2"),Value("J3")]:["","",""],
        Itime=Value("Версия")=="1"?Num("itime"):0,
        HeaderProtection=Value("Версия")=="3"&&Value("header")!="",
        DisableCookies=Cookies.IsEnabled&&Cookies.IsChecked==true,RandomTrailers=Trailers.IsEnabled&&Trailers.IsChecked==true
    };
    void RefreshAccount()
    {
        bool valid=false;
        try{valid=Registration.Exists&&Registration.Load().Valid();}catch{}
        string text=valid?"Личный профиль готов":Registration.Exists?"Профиль требует проверки":"Откройте «Свои данные» для первого запуска.";
        ProfileInfo.Text=text;
        AccountState.Text=Manual.IsChecked==true?"Используются ручные настройки":text;
        Forget.IsEnabled=Registration.Exists;
        Register.Visibility=ConsentPanel.Visibility=valid?Visibility.Collapsed:Visibility.Visible;
        Register.Content=Registration.Exists?"Завершить настройку":"Создать профиль";
    }
    void EstimatePlan()
    {
        if(!ready)return;
        int m=Mode.SelectedIndex;
        CustomPanel.IsEnabled=m==3;
        Description.Text=new[]{"Сравнение четырёх вариантов подключения с чередованием порядка.","Сравнение A–D и проверка размера, количества и содержимого пакетов.","Все группы параметров, интервалы, простой и имитация обрыва тестового туннеля.","Ваши параметры из вкладки «Настройки» и заданное число повторов."}[m];
        try{
            var plan=Plans.Create(m,Num("rounds",1,30),Plans.A,Num("pause",0,120),Idle.IsChecked==true,Media.IsChecked==true);
            Estimate.Text=$"Попыток: {plan.Count}. Ориентир {Minutes(plan,Num("timeout",1,30))} мин.";
        }catch{Estimate.Text="Проверьте параметры серии";}
    }
    static int Minutes(IEnumerable<Trial> items,int timeout)=>(int)Math.Ceiling(items.Sum(t=>Math.Max(1.0,t.Pause)+timeout*.65+(t.Recovery?220:0)+(t.Media?4:0))/60);
    void ModeChanged(object sender,SelectionChangedEventArgs e)=>EstimatePlan();
    void ChooseCustom(object sender,RoutedEventArgs e)=>Mode.SelectedIndex=3;
    void AccountClick(object sender,RoutedEventArgs e)=>Tabs.SelectedIndex=2;
    void ClearClick(object sender,RoutedEventArgs e){
        ((PasswordBox)fields["header"]).Clear();
        for(int i=0;i<11;i++){if(fields["id"+i] is PasswordBox pw)pw.Clear();else ((TextBox)fields["id"+i]).Clear();}
    }
    void ForgetClick(object sender,RoutedEventArgs e){
        if(MessageBox.Show("Убрать сохранённый профиль с этого ПК? Запись на стороне сервиса останется.",Title,MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        try{Registration.Forget();Consent.IsChecked=false;RefreshAccount();}catch{Warn("Не удалось удалить локальные данные.");}
    }
    void TermsClick(object sender,RoutedEventArgs e){
        try{Process.Start(new ProcessStartInfo(Registration.Terms){UseShellExecute=true});}catch{Warn(Registration.Terms);}
    }
    void Warn(string message)=>MessageBox.Show(this,message,Title,MessageBoxButton.OK,MessageBoxImage.Information);
    void GuideClick(object sender,RoutedEventArgs e)=>OpenDocument("START.txt");
    void LicensesClick(object sender,RoutedEventArgs e)=>OpenDocument("licenses");
    void OpenDocument(string name){
        try{Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,name)){UseShellExecute=true});}
        catch{Warn("Не удалось открыть встроенные материалы.");}
    }
    void Busy(bool busy){
        PlanPanel.IsEnabled=Basics.IsEnabled=Options.IsEnabled=Accounts.IsEnabled=History.IsEnabled=Start.IsEnabled=!busy;
        Export.IsEnabled=!busy&&study?.Results.Count>0;
        Resume.IsEnabled=!busy&&study?.Complete==false;
        Stop.IsEnabled=busy;
    }
    void Finish(){
        active?.Dispose();active=null;Busy(false);RefreshAccount();Remaining.Text="";
        if(closing)Close();
    }
    async void RegisterClick(object sender,RoutedEventArgs e){
        if(Consent.IsChecked!=true){Warn("Для регистрации требуется принятие условий. Также можно заполнить свои данные вручную.");return;}
        active=new();Busy(true);State.Text="Регистрация";Detail.Text="Запрашиваем личный профиль…";
        try{
            await Registration.Prepare(true,active.Token);
            Auto.IsChecked=true;Tabs.SelectedIndex=0;
            State.Text="Профиль готов";Detail.Text="Выберите режим и начните проверку.";
        }catch(OperationCanceledException){State.Text="Регистрация прервана";Detail.Text="Ответ сервиса не получен или запрос отменён.";}
        catch(HttpRequestException ex){State.Text="Нет профиля";Detail.Text="Ошибка подключения к сервису "+ex.StatusCode+". Проверьте сеть или используйте свои данные.";}
        catch{State.Text="Не удалось сохранить профиль";Detail.Text="Проверьте доступность сервиса и хранилища Windows.";}
        finally{Finish();}
    }
    Identity GetIdentity(){
        if(Manual.IsChecked!=true)return Registration.Load();
        return new(){
            PrivateKey=Value("id3"),IPv4=Value("id4"),IPv6=Value("id5"),PeerKey=Value("id6"),
            Reserved=Value("id7").Split([',',' ',';'],StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray(),
            Server=Value("id8"),Port=Num("id9",1)
        };
    }

    async void StartClick(object sender,RoutedEventArgs e)=>await Run(false);
    async void ResumeClick(object sender,RoutedEventArgs e)=>await Run(true);
    void StopClick(object sender,RoutedEventArgs e){active?.Cancel();Stop.IsEnabled=false;}
    void WindowClosing(object? sender,CancelEventArgs e){
        if(active!=null){e.Cancel=true;closing=true;active.Cancel();}
    }
    async Task Run(bool resume)
    {
        if(active!=null)return;
        Identity id;
        if(Manual.IsChecked!=true&&!Registration.Exists){Tabs.SelectedIndex=2;State.Text="Настройте профиль";Detail.Text="Создайте личный профиль или заполните свои данные.";return;}
        try{id=GetIdentity();if(!id.Valid())throw new FormatException();}
        catch{Tabs.SelectedIndex=2;Warn("Создайте личный профиль или выберите ручной режим. Проверьте обязательные поля, включая три байта через запятую.");return;}
        bool needsKey=resume?study?.Plan.Any(t=>t.Profile.HeaderProtection)==true:
            Mode.SelectedIndex==3&&Value("Версия")=="3"&&Value("header")!="";
        if(needsKey){
            id.HeaderKey=Value("header");
            if(!Identity.Key(id.HeaderKey)){Tabs.SelectedIndex=1;Warn("Введите ключ защиты заголовка из 32 байт в Base64.");return;}
        }
        if(resume&&(study==null||study.Complete||study.Manual!=(Manual.IsChecked==true)||study.LocalMarker!=id.Marker(study.Id))){
            Warn("Для продолжения выберите тот же профиль и порт.");return;
        }
        try{
            if(!resume){
                var plan=Plans.Create(Mode.SelectedIndex,Num("rounds",1,30),Mode.SelectedIndex==3?Custom():null,Num("pause",0,120),Idle.IsChecked==true,Media.IsChecked==true);
                study=new(){Participant=new(Provider.Text.Trim(),City.Text.Trim(),((ComboBoxItem)Network.SelectedItem).Content.ToString()!),
                    Mode=Mode.SelectedIndex,Timeout=Num("timeout",1,30),UdpPort=id.Port,Manual=Manual.IsChecked==true,Plan=plan};
                study.LocalMarker=id.Marker(study.Id);
            }
        }catch(FormatException ex){Tabs.SelectedIndex=1;Warn(ex.Message);return;}
        var current=study!;
        SetLocation(null,"Отчёт появится после первой завершённой попытки.");
        int previousCount=current.Results.Count;
        active=new();var token=active.Token;Busy(true);Tabs.SelectedIndex=0;
        try{
            State.Text="Подготовка";Detail.Text="Проверяем ядро и адрес сервера…";UpdateView();
            var runner=await Task.Run(()=>Runner.Create(Path.Combine(AppContext.BaseDirectory,"engine","mihomo.exe"),id,current.Timeout,token),token);
            current.Starts.Add(DateTimeOffset.UtcNow);
            current.StopReason=null;
            while(!current.Complete){
                int num=current.Results.Count+1;var trial=current.Plan[num-1];
                State.Text=$"Проверка {num} из {current.Plan.Count}";
                Detail.Text=trial.Recovery?"Простой и имитация обрыва только внутри теста":$"{Study.Category(trial.Group)}   {trial.Code}    /    Пауза {trial.Pause} с";
                var m=await Task.Run(()=>runner.Measure(num,trial,token),token);
                current.Results.Add(m);
                if(!current.Complete)await SaveReport(current);
                UpdateView();
            }
            State.Text="Проверка завершена";Detail.Text="Сохраняем отчёт…";Tabs.SelectedIndex=3;
        }catch(OperationCanceledException) when(token.IsCancellationRequested){
            current.StopReason=closing?"window-closed":"user-stop";
            State.Text="Остановлено";Detail.Text="Проверьте сохранённые результаты на вкладке «Результаты».";
        }
        catch(Exception ex){
            current.StopReason="error-"+ex.GetType().Name;
            State.Text="Проверка прервана";Detail.Text=ex switch{
            System.Net.Sockets.SocketException=>"Не удалось определить адрес сервера. Проверьте сеть и DNS.",
            FileNotFoundException or DirectoryNotFoundException or InvalidDataException=>"Проверьте, что архив распакован полностью и ядро не изменено.",
            _=>"Проверьте доступ к локальному процессу и папке данных. Код: "+ex.GetType().Name};}
        finally{
            try{
                if(current.Results.Count>previousCount){
                    bool ok=await SaveReport(current);
                    if(!ok)Detail.Text="Не удалось обновить JSON. Нажмите «Сохранить как…» на вкладке «Результаты».";
                    else if(current.Complete)Detail.Text="Готово. Передайте организатору один файл JSON.";
                }
            }finally{Finish();}
        }
    }
    void SetLocation(string? directory,string message){
        reportFolder=directory;
        ShowFolder.IsEnabled=directory!=null;
        SavedInfo.Text=message;
    }
    async Task<bool> SaveReport(Study current){
        bool historySaved=await Task.Run(current.TrySave);
        try{
            var saved=await Task.Run(()=>current.AutoSave());
            if(saved!=null){
                string location=saved.InBackupFolder?"Резервная папка. ":"";
                string warning=historySaved?"":"История временно недоступна. ";
                SetLocation(saved.Folder,$"{warning}{location}JSON · {saved.FilePath}");
                return true;
            }
        }catch(Exception){ /* Export errors must not interrupt measurements or window shutdown. */ }
        SetLocation(null,"Не удалось обновить отчёт. После остановки выберите «Сохранить как…».");
        return false;
    }
    void ShowFolderClick(object sender,RoutedEventArgs e){
        if(reportFolder==null)return;
        try{Process.Start(new ProcessStartInfo(reportFolder){UseShellExecute=true});}
        catch{Warn("Не удалось открыть папку отчёта.");}
    }
    void UpdateView(){
        if(study==null)return;
        var a=study.Results.Where(Study.Counted).ToArray();
        int n=study.Results.Count,total=study.Plan.Count;
        var ms=a.Where(m=>m.Ok).Select(m=>m.TimeMs!.Value).Order().ToArray();
        int b=ms.Length;
        Bar.Maximum=total;Bar.Value=n;Counter.Text=$"Завершено {n} из {total}";
        Remaining.Text=active==null?"":$"Осталось около {Minutes(study.Plan.Skip(n),study.Timeout)} мин.";
        Passed.Text=$"{b} / {a.Length}";Fast.Text=ms.Count(x=>x<1000).ToString();
        Median.Text=b==0?"—":$"{(ms[(b-1)/2]+ms[b/2]+1)/2} мс";
        var scores=study.Scores();
        var winner=scores.FirstOrDefault(x=>x.Group=="comparison"&&x.Successful>0);
        Best.Text=winner==null?"Показан первый запрос каждой попытки без прогрева. Подробности — в отчёте.":
            $"Лучший результат среди A–D сейчас у {Study.Description(winner.Code)}. Успешно {winner.Successful} из {winner.Attempts}.";
        GridResults.ItemsSource=scores.Select(x=>new{Category=Study.Category(x.Group),Label=Study.Description(x.Code),
            Count=$"{x.Successful}/{x.Attempts}",Rate=$"{x.Rate:F1}%",x.Fast,Time=x.MedianMs is int t?$"{t} мс":"—"}).ToList();
    }
    void ExportClick(object sender,RoutedEventArgs e){
        if(study==null)return;
        var dialog=new SaveFileDialog{FileName=study.Name,InitialDirectory=reportFolder??Study.ProgramFolder,
            Filter="Полный отчёт (*.json)|*.json|Копия для чтения (*.md)|*.md|Архив прежнего формата (*.zip)|*.zip",AddExtension=true};
        if(dialog.ShowDialog()!=true)return;
        try{
            study.Export(dialog.FileName);
            SetLocation(Path.GetDirectoryName(dialog.FileName),dialog.FileName);
            State.Text="Отчёт сохранён";Detail.Text="Передайте файл организатору теста вручную.";
        }
        catch{Warn("Не удалось записать файл. Проверьте доступ к папке.");}
    }
    void HistoryClick(object sender,RoutedEventArgs e){
        try{
            Directory.CreateDirectory(Study.Storage);
            var dialog=new OpenFileDialog{InitialDirectory=Study.Storage,Filter="Сохранённые серии (*.json.gz)|*.json.gz|Резервные снимки (*.new)|*.json.gz.new"};
            if(dialog.ShowDialog()!=true)return;
            var path=Path.GetFullPath(dialog.FileName);
            if(!string.Equals(Path.GetDirectoryName(path),Study.Storage,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
            study=Study.Read(path);UpdateView();Busy(false);
            SetLocation(null,"Серия из истории. Для экспорта нажмите «Сохранить как…».");
            State.Text=study.Complete?"Серия завершена":"Серия приостановлена";
            Detail.Text=$"{study.Created.LocalDateTime:g}   {study.Participant.City}   {study.Participant.Provider}";
        }catch{Warn("Не удалось открыть серию. Выберите сохранённую запись в папке истории.");}
    }
}
