<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <PageHeader Sub="{Binding Routing.RuleCount}">
      <Button Content="Вверх" Command="{Binding Routing.UpCmd}" IsEnabled="{Binding Routing.HasSelected}" Margin="0,0,8,0" Padding="14,6"/>
      <Button Content="Вниз" Command="{Binding Routing.DownCmd}" IsEnabled="{Binding Routing.HasSelected}" Margin="0,0,8,0" Padding="14,6"/>
      <Button Content="Удалить" Command="{Binding Routing.RemoveRuleCmd}" IsEnabled="{Binding Routing.HasSelected}" Margin="0,0,8,0" Padding="14,6"/>
      <Button Style="{StaticResource PrimaryButton}" Command="{Binding Routing.AddRuleCmd}" Padding="16,6"><StackPanel Orientation="Horizontal"><Icon Glyph="E710" Size="13" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Простое правило"/></StackPanel></Button>
    </PageHeader>
    <ListView Grid.Row="1" ItemsSource="{Binding Routing.Rules}" SelectedItem="{Binding Routing.Selected, Mode=TwoWay}" SelectionMode="Single">
      <ListView.ItemTemplate><DataTemplate>
        <Grid MinWidth="700" Padding="0,8"><Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition Width="*"/><ColumnDefinition Width="300"/></Grid.ColumnDefinitions>
          <TextBlock Text="{Binding Number}" Style="{StaticResource Muted}" VerticalAlignment="Center"/>
          <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Match}" TextWrapping="Wrap"/><TextBlock Text="{Binding Note}" Style="{StaticResource Muted}" TextWrapping="Wrap" Visibility="{Vis HasNote}"/></StackPanel>
          <TextBlock Grid.Column="2" Text="{Binding Action}" VerticalAlignment="Center" FontWeight="SemiBold" TextWrapping="Wrap"/>
        </Grid></DataTemplate></ListView.ItemTemplate>
    </ListView>
  </Grid>
</UserControl>
