<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="История" Sub="Трафик и обрывы связи">
      <ComboBox ItemsSource="{Binding HistoryTabs}" SelectedIndex="{Binding HistoryTab, Mode=TwoWay}" Width="170" Margin="0,0,8,0"/>
      <ComboBox Visibility="{Vis HistoryShowsTraffic}" ItemsSource="{Binding History.Periods}" SelectedIndex="{Binding History.PeriodIndex, Mode=TwoWay}" Width="150"/>
      <Button Visibility="{Vis HistoryShowsTraffic}" Content="Обновить" Command="{Binding History.RefreshCmd}" Margin="8,0,0,0" Padding="16,6"/>
    </PageHeader>
    <StackPanel Visibility="{Vis HistoryShowsBreaks}">
      <Grid ColumnSpacing="12" Margin="0,0,0,18">
        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Border Style="{StaticResource Card}" Padding="16,12"><StackPanel Spacing="2"><TextBlock Text="Обрывы за 30 дней" Style="{StaticResource Muted}" FontSize="12"/><TextBlock Text="{Binding BreaksTotal}" FontSize="16" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/></StackPanel></Border>
        <Border Grid.Column="1" Style="{StaticResource Card}" Padding="16,12"><StackPanel Spacing="2"><TextBlock Text="Самый долгий" Style="{StaticResource Muted}" FontSize="12"/><TextBlock Text="{Binding BreaksLongest}" FontSize="16" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/></StackPanel></Border>
        <Border Grid.Column="2" Style="{StaticResource Card}" Padding="16,12"><StackPanel Spacing="2"><TextBlock Text="Чаще всего" Style="{StaticResource Muted}" FontSize="12"/><TextBlock Text="{Binding BreaksMost}" FontSize="16" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/></StackPanel></Border>
        <Border Grid.Column="3" Style="{StaticResource Card}" Padding="16,12"><StackPanel Spacing="2"><TextBlock Text="Из-за вашего интернета" Style="{StaticResource Muted}" FontSize="12"/><TextBlock Text="{Binding BreaksOwn}" FontSize="16" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/></StackPanel></Border>
      </Grid>
      <TextBlock Text="Обрывы по дням" Style="{StaticResource Section}" Margin="2,0,0,8"/>
      <Border Style="{StaticResource Card}" Padding="18,14" Margin="0,0,0,18"><ctl:BreakDaysChart Days="{Binding BreakDays}"/></Border>
      <TextBlock Text="Список" Style="{StaticResource Section}" Margin="2,0,0,8"/>
      <Border Style="{StaticResource Card}" Padding="18,10">
        <StackPanel Spacing="4"><TextBlock Text="Обрывов не было" Visibility="{Vis NoBreaks}" Margin="0,6"/>
          <ItemsControl ItemsSource="{Binding BreakRows}"><ItemsControl.ItemTemplate><DataTemplate><Grid Height="38" ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="140"/><ColumnDefinition Width="100"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding When}" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Length}" VerticalAlignment="Center"/><TextBlock Grid.Column="2" Text="{Binding Server}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/><StackPanel Grid.Column="3" Orientation="Horizontal" VerticalAlignment="Center"><Ellipse Width="8" Height="8" Fill="{Brush PingBrush Kind}" Margin="0,0,8,0"/><TextBlock Text="{Binding End}"/></StackPanel></Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
          <Button Content="{Binding MoreBreaks}" Command="{Binding MoreBreaksCmd}" Visibility="{Vis HasMoreBreaks}" Padding="16,6" Margin="0,4,0,4"/>
          <TextBlock Text="{Binding BreaksNote}" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap" Margin="0,6,0,4"/>
        </StackPanel>
      </Border>
      <Grid ColumnSpacing="16" Margin="2,16,0,0" Visibility="{Vis CanSendBreaks}"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Button Content="Отправить в поддержку" Command="{Binding SendBreaksCmd}" Style="{StaticResource PrimaryButton}" Padding="18,8"/>
        <TextBlock Grid.Column="1" Text="Уйдут время, длительность, сервер и чем кончилось. Сайты и программы не отправляются." Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap" VerticalAlignment="Center"/></Grid>
      <StackPanel Spacing="4" Margin="2,16,0,0" Visibility="{Vis BreaksWereSent}"><TextBlock Text="{Binding BreaksAnswer}" FontSize="16" FontWeight="SemiBold" Foreground="{Brush PingBrush BreaksAnswerKind}"/><TextBlock Text="{Binding BreaksAnswerText}" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel>
    </StackPanel>
    <StackPanel Visibility="{Vis HistoryShowsTraffic}">
    <Border Style="{StaticResource Card}" Padding="22,16" Margin="0,0,0,18">
      <StackPanel Orientation="Horizontal">
        <StackPanel Margin="0,0,48,0"><TextBlock Text="Загрузка" Style="{StaticResource Muted}"/><TextBlock Text="{Binding History.TotalDown}" FontSize="24" FontWeight="SemiBold"/></StackPanel>
        <StackPanel Margin="0,0,48,0"><TextBlock Text="Отдача" Style="{StaticResource Muted}"/><TextBlock Text="{Binding History.TotalUp}" FontSize="24" FontWeight="SemiBold"/></StackPanel>
        <StackPanel><TextBlock Text="Сессий" Style="{StaticResource Muted}"/><TextBlock Text="{Binding History.SessionCount}" FontSize="24" FontWeight="SemiBold"/></StackPanel>
      </StackPanel>
    </Border>
    <StackPanel Visibility="{Vis History.HasCharts}">
      <Grid ColumnSpacing="12" Margin="0,0,0,12">
        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Border Style="{StaticResource Card}" Padding="16,12"><StackPanel Spacing="2"><TextBlock Text="Самый загруженный день" Style="{StaticResource Muted}" FontSize="12"/><TextBlock Text="{Binding History.PeakDayText}" FontSize="16" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/></StackPanel></Border>
        <Border Grid.Column="1" Style="{StaticResource Card}" Padding="16,12"><StackPanel Spacing="2"><TextBlock Text="Чаще всего" Style="{StaticResource Muted}" FontSize="12"/><TextBlock Text="{Binding History.PeakHourText}" FontSize="16" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/></StackPanel></Border>
        <Border Grid.Column="2" Style="{StaticResource Card}" Padding="16,12"><StackPanel Spacing="2"><TextBlock Text="Больше всего трафика" Style="{StaticResource Muted}" FontSize="12"/><TextBlock Text="{Binding History.TopProgramText}" FontSize="16" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/></StackPanel></Border>
        <Border Grid.Column="3" Style="{StaticResource Card}" Padding="16,12"><StackPanel Spacing="2"><TextBlock Text="Через VPN" Style="{StaticResource Muted}" FontSize="12"/><TextBlock Text="{Binding History.VpnShareText}" FontSize="16" FontWeight="SemiBold"/></StackPanel></Border>
      </Grid>
      <TextBlock Text="Трафик по дням" Style="{StaticResource Section}" Margin="2,0,0,8"/>
      <Border Style="{StaticResource Card}" Padding="18,14" Margin="0,0,0,18"><ctl:DayBarsChart Bars="{Binding History.DayBars}"/></Border>
      <Grid ColumnSpacing="18" Margin="0,0,0,18">
        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <StackPanel><TextBlock Text="Когда больше всего (по часам недели)" Style="{StaticResource Section}" Margin="2,0,0,8"/><Border Style="{StaticResource Card}" Padding="18,14"><ctl:WeekHeatChart Map="{Binding History.Heat}"/></Border></StackPanel>
        <StackPanel Grid.Column="1"><TextBlock Text="Программы за период" Style="{StaticResource Section}" Margin="2,0,0,8"/><Border Style="{StaticResource Card}" Padding="18,14"><ctl:ProgramBarsChart Bars="{Binding History.ProgramBars}"/></Border></StackPanel>
      </Grid>
    </StackPanel>
    <TextBlock Text="Сейчас" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <Border Style="{StaticResource Card}" Padding="18,10" Margin="0,0,0,18">
      <StackPanel>
        <TextBlock Text="Нет подключения: программы появятся, когда VPN включён" Style="{StaticResource Muted}" Visibility="{Vis History.NoLive}"/>
        <ItemsControl ItemsSource="{Binding History.Live}">
          <ItemsControl.ItemTemplate><DataTemplate>
            <Grid Height="34"><Grid.ColumnDefinitions><ColumnDefinition Width="*" MinWidth="150"/><ColumnDefinition Width="110"/><ColumnDefinition Width="110"/><ColumnDefinition Width="110"/><ColumnDefinition Width="110"/><ColumnDefinition Width="170"/></Grid.ColumnDefinitions>
              <TextBlock Text="{Binding Name}" FontWeight="SemiBold" VerticalAlignment="Center"/>
              <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center"><Ellipse Width="8" Height="8" Fill="{Brush PingBrush RouteKind}" Margin="0,0,8,0"/><TextBlock Text="{Binding Route}" Style="{StaticResource Muted}"/></StackPanel>
              <TextBlock Grid.Column="2" Text="{Binding Down}" VerticalAlignment="Center"/><TextBlock Grid.Column="3" Text="{Binding Up}" VerticalAlignment="Center"/>
              <TextBlock Grid.Column="4" Text="{Binding Total}" Style="{StaticResource Muted}" VerticalAlignment="Center"/><TextBlock Grid.Column="5" Text="{Binding Host}" Style="{StaticResource Mono}" Opacity="0.7" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
            </Grid>
          </DataTemplate></ItemsControl.ItemTemplate>
        </ItemsControl>
      </StackPanel>
    </Border>
    <TextBlock Text="Сессии" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <Border Style="{StaticResource Card}" Padding="18,8" Margin="0,0,0,18">
      <StackPanel><TextBlock Text="Пока нет записей: сессия появится после первого подключения" Style="{StaticResource Muted}" Visibility="{Vis History.NoSessions}" Margin="0,4"/>
      <ItemsControl ItemsSource="{Binding History.Sessions}">
        <ItemsControl.ItemTemplate><DataTemplate>
          <Grid Height="36"><Grid.ColumnDefinitions><ColumnDefinition Width="140"/><ColumnDefinition Width="*" MinWidth="120"/><ColumnDefinition Width="140"/><ColumnDefinition Width="100"/><ColumnDefinition Width="100"/><ColumnDefinition Width="100"/><ColumnDefinition Width="*" MinWidth="120"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Date}" VerticalAlignment="Center"/><Grid Grid.Column="1" ColumnSpacing="8" VerticalAlignment="Center" Margin="0,0,12,0"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><Border Width="22" Height="15" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080" Visibility="{Vis HasFlag}" VerticalAlignment="Center"><Image Source="{Brush FlagImage Country}" Stretch="UniformToFill"/></Border><TextBlock Grid.Column="1" Text="{Binding NodeText}" FontWeight="SemiBold" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/></Grid>
            <TextBlock Grid.Column="2" Text="{Binding Mode}" Style="{StaticResource Muted}" VerticalAlignment="Center"/><TextBlock Grid.Column="3" Text="{Binding Duration}" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="4" Text="{Binding Down}" VerticalAlignment="Center" Foreground="#2EC27E"/><TextBlock Grid.Column="5" Text="{Binding Up}" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="6" Text="{Binding Programs}" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          </Grid>
        </DataTemplate></ItemsControl.ItemTemplate>
      </ItemsControl></StackPanel>
    </Border>
    <TextBlock Text="Таблица по дням" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <Border Style="{StaticResource Card}" Padding="18,8" Margin="0,0,0,18">
      <StackPanel><TextBlock Text="Пока нет записей" Style="{StaticResource Muted}" Visibility="{Vis History.NoDays}" Margin="0,4"/>
      <ItemsControl ItemsSource="{Binding History.Days}">
        <ItemsControl.ItemTemplate><DataTemplate>
          <Grid Height="32"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="140"/><ColumnDefinition Width="140"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Date}" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Down}" VerticalAlignment="Center" Foreground="#2EC27E"/><TextBlock Grid.Column="2" Text="{Binding Up}" VerticalAlignment="Center"/>
          </Grid>
        </DataTemplate></ItemsControl.ItemTemplate>
      </ItemsControl></StackPanel>
    </Border>
    <TextBlock Text="Трафик по программам за период" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <Border Style="{StaticResource Card}" Padding="18,8">
      <StackPanel><TextBlock Text="Пока нет записей" Style="{StaticResource Muted}" Visibility="{Vis History.NoPrograms}" Margin="0,4"/>
      <ItemsControl ItemsSource="{Binding History.Programs}">
        <ItemsControl.ItemTemplate><DataTemplate>
          <Grid Height="32"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="140"/><ColumnDefinition Width="140"/><ColumnDefinition Width="130"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Name}" FontWeight="SemiBold" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Down}" VerticalAlignment="Center" Foreground="#2EC27E"/><TextBlock Grid.Column="2" Text="{Binding Up}" VerticalAlignment="Center"/>
            <StackPanel Grid.Column="3" Orientation="Horizontal" VerticalAlignment="Center"><Ellipse Width="8" Height="8" Fill="{Brush PingBrush RouteKind}" Margin="0,0,8,0"/><TextBlock Text="{Binding Route}" Style="{StaticResource Muted}"/></StackPanel>
          </Grid>
        </DataTemplate></ItemsControl.ItemTemplate>
      </ItemsControl></StackPanel>
    </Border>
  </StackPanel>
  </StackPanel></ScrollViewer>
</UserControl>
