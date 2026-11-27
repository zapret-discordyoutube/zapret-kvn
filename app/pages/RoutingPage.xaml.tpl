<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,16,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <PageHeader Title="Маршрутизация" Sub="Правила проверяются сверху вниз, первое совпадение побеждает">
      <Button Content="Применить" Command="{Binding ApplyRoutingCmd}" Style="{StaticResource PrimaryButton}" Padding="18,6"/>
    </PageHeader>
    <Row Grid.Row="1" Icon="E8AB" Title="По умолчанию" Desc="Куда идёт трафик, который не подошёл ни под одно правило"><ComboBox ItemsSource="{Binding DefaultOutbounds}" SelectedIndex="{Binding DefaultOutbound, Mode=TwoWay}" Width="170"/></Row>
    <Grid Grid.Row="2" Margin="0,12,0,0">
      <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="16"/><ColumnDefinition Width="400"/></Grid.ColumnDefinitions>
      <Border Style="{StaticResource Card}" Padding="8">
        <Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
          <StackPanel Orientation="Horizontal" Margin="8,4,8,8">
            <Button Command="{Binding AddRuleCmd}" Padding="14,5" Margin="0,0,8,0"><StackPanel Orientation="Horizontal"><Icon Glyph="E710" Size="12" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Правило"/></StackPanel></Button>
            <Button x:Name="MoreBtn" Style="{StaticResource GhostButton}"><Icon Glyph="E712" Size="16"/></Button>
          </StackPanel>
          <ListView Grid.Row="1" ItemsSource="{Binding Rules}" SelectedItem="{Binding SelectedRule, Mode=TwoWay}" SelectionMode="Single">
            <ListView.ItemTemplate><DataTemplate>
              <Grid Height="52" MinWidth="420" Opacity="{Binding Dim}"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                <Toggle Bind="Enabled" Margin="0,0,14,0" VerticalAlignment="Center"/>
                <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Match}" FontWeight="SemiBold"/><TextBlock Text="{Binding Kind}" Style="{StaticResource Muted}"/></StackPanel>
                <Border Grid.Column="2" Style="{StaticResource Pill}" VerticalAlignment="Center" Margin="0,0,8,0" Padding="12,4"><TextBlock Text="{Binding Action}" FontWeight="SemiBold" Foreground="{Brush RouteBrush Action}"/></Border>
              </Grid></DataTemplate></ListView.ItemTemplate>
          </ListView>
        </Grid>
      </Border>
      <Border Grid.Column="2" Style="{StaticResource Card}"><Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
        <StackPanel><TextBlock Text="Конфигурация sing-box" Style="{StaticResource Section}" Margin="0,0,0,2"/><TextBlock Text="Исходный JSON: приложение показывает его как есть" Style="{StaticResource Muted}" Margin="0,0,0,10"/></StackPanel>
        <ScrollViewer Grid.Row="1" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Auto"><TextBlock Text="{Binding RuleJson}" Style="{StaticResource Mono}" TextWrapping="NoWrap"/></ScrollViewer></Grid></Border>
    </Grid>
  </Grid>
</UserControl>
