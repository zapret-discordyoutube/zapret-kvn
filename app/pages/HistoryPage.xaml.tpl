<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="История" Sub="Трафик по сессиям, дням и программам">
      <ComboBox ItemsSource="{Binding History.Periods}" SelectedIndex="{Binding History.PeriodIndex, Mode=TwoWay}" Width="150"/>
      <Button Content="Обновить" Command="{Binding History.RefreshCmd}" Margin="8,0,0,0" Padding="16,6"/>
    </PageHeader>
    <Border Style="{StaticResource Card}" Padding="22,16" Margin="0,0,0,18">
      <StackPanel Orientation="Horizontal">
        <StackPanel Margin="0,0,48,0"><TextBlock Text="Загрузка" Style="{StaticResource Muted}"/><TextBlock Text="{Binding History.TotalDown}" FontSize="24" FontWeight="SemiBold"/></StackPanel>
        <StackPanel Margin="0,0,48,0"><TextBlock Text="Отдача" Style="{StaticResource Muted}"/><TextBlock Text="{Binding History.TotalUp}" FontSize="24" FontWeight="SemiBold"/></StackPanel>
        <StackPanel><TextBlock Text="Сессий" Style="{StaticResource Muted}"/><TextBlock Text="{Binding History.SessionCount}" FontSize="24" FontWeight="SemiBold"/></StackPanel>
      </StackPanel>
    </Border>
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
            <TextBlock Text="{Binding Date}" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Node}" FontWeight="SemiBold" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="2" Text="{Binding Mode}" Style="{StaticResource Muted}" VerticalAlignment="Center"/><TextBlock Grid.Column="3" Text="{Binding Duration}" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="4" Text="{Binding Down}" VerticalAlignment="Center" Foreground="#2EC27E"/><TextBlock Grid.Column="5" Text="{Binding Up}" VerticalAlignment="Center"/>
            <TextBlock Grid.Column="6" Text="{Binding Programs}" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          </Grid>
        </DataTemplate></ItemsControl.ItemTemplate>
      </ItemsControl></StackPanel>
    </Border>
    <TextBlock Text="Трафик по дням" Style="{StaticResource Section}" Margin="2,0,0,8"/>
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
  </StackPanel></ScrollViewer>
</UserControl>
